# Hàm dùng chung. Tương thích bash 3.2 của macOS.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
LOCAL="$ROOT/.local"
RUNS="$ROOT/.runtime/runs"
PG_VERSION="18.7.0"
PG_SHA_darwin_arm64="86456c0ed99d2466524eaa074db6580cf7d748b91042e252c83eaca9a9d216e7"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# Không để lại tiến trình biên dịch nền sau khi script kết thúc.
export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false

say() { printf '%s\n' "$*"; }
die() { printf 'Lỗi: %s\n' "$*" >&2; exit 1; }

# Bỏ phần dự án không dùng (JIT LLVM, PL/Python, header), giảm khoảng 180 MB. Máy chủ chạy với jit=off.
trim_pg() {
  local d="${1:?}" x
  for x in include share/doc lib/libLLVM.dylib lib/llvmjit.dylib lib/llvmjit_types.bc lib/bitcode lib/python3.13 lib/Python; do rm -rf "${d:?}/$x"; done
}

# Tìm PostgreSQL: biến FSVN_PG_BIN, rồi bản tải riêng cho dự án, rồi bản cài sẵn trên máy.
pg_bin() {
  if [ -n "${FSVN_PG_BIN:-}" ]; then echo "$FSVN_PG_BIN"; return; fi
  local own="$LOCAL/tools/postgresql-$PG_VERSION/bin"
  if [ -x "$own/postgres" ]; then echo "$own"; return; fi
  if command -v pg_ctl >/dev/null 2>&1; then dirname "$(command -v pg_ctl)"; return; fi
  if [ "$(uname -s)-$(uname -m)" != "Darwin-arm64" ]; then
    die "Cài PostgreSQL 16 trở lên hoặc đặt FSVN_PG_BIN tới thư mục bin."
  fi
  local name="postgresql-$PG_VERSION-aarch64-apple-darwin" tmp
  tmp="$(mktemp -d "${TMPDIR:-/tmp}/fsvn-pg.XXXXXX")"
  say "Tải $name (khoảng 85 MB)…" >&2
  curl -fsSL -o "$tmp/pg.tgz" "https://github.com/theseus-rs/postgresql-binaries/releases/download/$PG_VERSION/$name.tar.gz"
  [ "$(shasum -a 256 "$tmp/pg.tgz" | cut -d' ' -f1)" = "$PG_SHA_darwin_arm64" ] || { rm -rf "${tmp:?}"; die "Mã băm PostgreSQL không khớp."; }
  mkdir -p "$LOCAL/tools"
  tar xzf "$tmp/pg.tgz" -C "$LOCAL/tools"
  mv "$LOCAL/tools/$name" "$LOCAL/tools/postgresql-$PG_VERSION"
trim_pg "$LOCAL/tools/postgresql-$PG_VERSION"
  rm -rf "${tmp:?}"
  echo "$own"
}

free_port() { # $1: cổng ưu tiên
  local p="$1"
  while lsof -nP -iTCP:"$p" -sTCP:LISTEN >/dev/null 2>&1; do p=$((p + 1)); done
  echo "$p"
}

started_at() { ps -o lstart= -p "$1" 2>/dev/null | tr -s ' ' | sed 's/^ //;s/ $//'; }

# Manifest: tên | pid | giờ khởi động | cổng | cwd/dữ liệu
record() { printf '%s|%s|%s|%s|%s\n' "$2" "$3" "$(started_at "$3")" "$4" "$5" >> "$1/manifest"; }

# Dừng đúng tiến trình đã ghi: PID phải còn cùng giờ khởi động, tránh nhầm khi hệ thống dùng lại PID.
stop_run() { # $1: thư mục run, $2: 1 = chỉ xem trước
  local run="$1" dry="${2:-0}" name pid at port where i
  [ -f "$run/manifest" ] || return 0
  # Dừng theo thứ tự ngược để API đóng trước cơ sở dữ liệu.
  awk '{a[NR]=$0} END {for (i=NR;i>0;i--) print a[i]}' "$run/manifest" | while IFS='|' read -r name pid at port where; do
    if [ -z "$at" ] || [ "$(started_at "$pid")" != "$at" ]; then say "  $name (PID $pid) đã thoát"; continue; fi
    if [ "$dry" = 1 ]; then say "  sẽ dừng $name (PID $pid, cổng $port)"; continue; fi
    if [ "$name" = postgres ]; then kill -INT "$pid"; else kill -TERM "$pid"; fi
    for i in $(seq 1 100); do [ "$(started_at "$pid")" = "$at" ] || break; sleep 0.1; done
    if [ "$(started_at "$pid")" = "$at" ]; then say "  $name (PID $pid) chưa thoát sau 10 giây"; exit 1; fi
    say "  đã dừng $name (PID $pid)"
  done
}

random_secret() { LC_ALL=C tr -dc 'A-HJ-NP-Za-km-z2-9' < /dev/urandom | head -c 24 || true; }

# Khởi động PostgreSQL. $1 run, $2 thư mục dữ liệu, $3 cổng, $4 tệp mật khẩu, $5 cờ thêm
start_pg() {
  local run="$1" data="$2" port="$3" pw="$4" extra="${5:-}" bin
  bin="$(pg_bin)"
  if [ ! -f "$data/PG_VERSION" ]; then
    mkdir -p "$(dirname "$data")"
    "$bin/initdb" -D "$data" -U fsvn --pwfile="$pw" --auth=scram-sha-256 -E UTF8 --locale=C --locale-provider=icu --icu-locale=vi-VN >"$run/initdb.log" 2>&1 || { cat "$run/initdb.log" >&2; die "initdb thất bại"; }
  fi
  # shellcheck disable=SC2086
  "$bin/pg_ctl" -D "$data" -l "$run/postgres.log" -w -t 30 -o "-p $port -c listen_addresses=127.0.0.1 -c jit=off -c unix_socket_directories='' $extra" start >/dev/null || { tail -5 "$run/postgres.log" >&2; die "PostgreSQL không khởi động"; }
  record "$run" postgres "$(head -1 "$data/postmaster.pid")" "$port" "$data"
}

new_run() { local r="$RUNS/$(date +%Y%m%d-%H%M%S)-$$-$1"; mkdir -p "$r"; echo "$r"; }
