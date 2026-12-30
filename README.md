English | [Tiếng Việt](#tiếng-việt)

[Handover notes (Vietnamese)](HANDOFF.md) · [Legal and technical sources (Vietnamese)](RESEARCH.md) · [Sample acceptance record (PDF)](docs/minh-chung/bien-ban-mau.pdf)

# FieldService VN

> **One job, from the office to the site and back to accounting, even with no signal.** Work orders for HVAC service teams of under 50 people in Vietnam.

[![License: Proprietary](https://img.shields.io/badge/License-Proprietary-lightgrey.svg)](LICENSE)
![Version 0.1.0](https://img.shields.io/badge/Version-0.1.0-blue)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)
![React 19](https://img.shields.io/badge/React-19-149eca)
![PostgreSQL 16+](https://img.shields.io/badge/PostgreSQL-16%2B-336791)
![Field app works offline](https://img.shields.io/badge/Field%20app-works%20offline-green)
![Status: internal testing](https://img.shields.io/badge/Status-internal%20testing-orange)

> **Internal test version.** Use the made-up demo data only. Tax handling, the recording notice and data retention need review by a qualified person before any real customer is involved.

## Demo

![Silent preview: the signal drops, the app reloads with nothing lost, the customer signs offline, and the record is confirmed once back online](docs/demo/preview.gif)

[Download the full video](docs/demo/FieldService-VN-demo.mp4?raw=true) (2 min 41 s, 9 MB, Vietnamese narration, [subtitles](docs/demo/FieldService-VN-demo.vi.srt)) or the [41-second vertical cut](docs/demo/FieldService-VN-demo-vertical.mp4?raw=true) (5 MB).

It follows one repair, from the first call to the accountant's desk. The screens come from the real app, running in Chrome on a computer with made-up data. The suggested error code in the video is labelled sample data, not real speech recognition.

---

## Overview

The office creates a job and assigns it. The technician works in a phone-sized web app that keeps saving when the network drops. The customer signs on that screen, and accounting gets one request with the dates and amounts it needs.

```
Service request (phone, Zalo or in person, typed in by the office)
  → Scheduled and assigned, with clashes and missing certificates flagged
  → Checks, readings, photos, voice notes and materials recorded, online or offline
  → Quote approved by a supervisor, then accepted or rejected by the customer
  → Work completed, and the customer signs exactly what is on the screen
  → Accounting reviews the request and records the invoice number
```

Everything runs on one computer and listens only on `127.0.0.1`. The interface is in Vietnamese.

### What works and what does not yet

| Part | State |
| --- | --- |
| Jobs, checklists, photos, quotes, signatures, documents | Work with demo data |
| Working offline and syncing later | Works in desktop Chrome. Not tried on a real phone |
| Voice notes | Recorded and played back |
| Voice to text | Connector ready with `--whisper`, for a whisper.cpp server you run on the same computer. Tested with a stand-in server only, **not yet with a real speech model** |
| Suggested symptom, error code and serial | Fixed rules, not AI. They read the voice text, so they need `--whisper`, or `--ai-fixture` for labelled sample text. Otherwise everything is typed in |
| Local AI model | Optional, with `--ollama`. The small model tested got 5 of 10 error codes and 1 of 10 symptoms right, so it is not usable yet |
| Sending to an invoice provider | Simulated. Nothing leaves the computer |
| On-screen signature | Confirms the service. It is not a digital signature |

---

## Features

- **Offline field work**: jobs, notes, photos and signatures are kept on the device and sent when the app is open and back online
- **No silent overwrites**: a retry is recorded once. If two devices change the same item, the later one has to choose
- **Assignment checks**: overlapping jobs, or refrigerant equipment given to someone without a certificate, need a written reason
- **Safety stop**: a technician can stop a job at once. Only the dispatcher or owner can lift the stop
- **Versioned quotes**: line discounts, several tax rates and fixed rounding. Older versions stay on file
- **Signatures tied to content**: what the customer signed is stored with a checksum, and any later change needs a new signature
- **Voice with consent**: recording starts only after the speaker agrees. Withdrawing consent removes the recording and anything suggested from it
- **People decide**: a suggestion shows its source and enters the job only after someone checks it
- **Separate companies**: each company's jobs, files and documents are closed to the others

### Roles

| Role | Main tasks |
| --- | --- |
| Owner | Everything in the office, plus the full activity log |
| Dispatcher | Create, schedule, assign, cancel, close and reopen jobs. Draft quotes |
| Supervisor | Draft and approve quotes, close jobs |
| Technician | Work on assigned jobs only. Record the customer's decision and signature |
| Accountant | Review invoice requests, record payments and invoice numbers |

### Documents

Every document has an A4 preview, a PDF and a Word file.

| Document | Excel too |
| --- | :---: |
| Job sheet, without prices | |
| Incident record | |
| Quote | ✓ |
| Acceptance record | |
| Materials list | ✓ |
| Invoice data for accounting, not an invoice | ✓ |

| Technician: job details | Office: day schedule |
| :---: | :---: |
| <img src="docs/minh-chung/01-phieu-dien-thoai.png" width="220" alt="Job details on a phone-sized screen"> | <img src="docs/minh-chung/07-lich-dieu-phoi.png" width="520" alt="Day schedule with one row per technician"> |

---

## Installation

Installing or using the app needs written permission from the owner; see [License](#license).

You need .NET SDK 10.0.404 or a later 10.0.4xx patch, Node.js 24 and Google Chrome.

| Platform | State |
| --- | --- |
| macOS, Apple silicon | Tested on macOS 15. PostgreSQL 18.7 is downloaded for the project (about 85 MB) |
| Other systems | Not tested. The scripts need Bash and PostgreSQL 16 or later. Set `FSVN_PG_BIN` if it is not on your `PATH` |

```sh
git clone https://github.com/jtuongdang/field-service-VN.git
cd field-service-VN
scripts/dev-up
```

The first run installs packages, builds the app, and creates the database and demo data. Open <http://localhost:5187>; if that port is busy, the script prints another one.

| Option | Effect |
| --- | --- |
| `--ai-fixture` | Labelled sample text for voice notes and equipment labels |
| `--whisper` | Turn voice notes into text with a [whisper.cpp server](https://github.com/ggml-org/whisper.cpp/tree/master/examples/server) already running on `127.0.0.1:8080`. Needs `ffmpeg`. Set `Ai__WhisperUrl` for another local port |
| `--ollama` | Draft suggestions with a model already running in Ollama on this computer. Add `--ai-fixture` to see them in the app |
| `--no-build` | Start without rebuilding |

Stop it with `scripts/dev-down`. Your data stays in `.local`.

---

## Try it

Demo accounts share a random password, created on your computer in `.local/demo-password`.

| Account | Role |
| --- | --- |
| `chu.doi` | Owner |
| `dieu.phoi` | Dispatcher |
| `giam.sat` | Supervisor |
| `ky.thuat1`, `ky.thuat2` | Technicians. Only the first has a refrigerant certificate |
| `ke.toan` | Accountant |
| `b.dieu.phoi`, `b.ky.thuat` | Dispatcher and technician of a second company |

1. **Create a job** as `dieu.phoi` with *Tạo phiếu*, then assign it to `ky.thuat1`.
2. **Do the work** as `ky.thuat1` in another browser profile. To go offline, choose *Offline* in the Network tab of Chrome DevTools. Turning Wi-Fi off has no effect, because the app runs on the same computer.
3. **Quote extra costs** as `dieu.phoi`, approve the quote as `giam.sat`, then record the customer's decision as `ky.thuat1`.
4. **Complete and sign**: finish the job, let the customer read the record, then sign.
5. **Hand over to accounting** as `ke.toan` in *Kế toán*.

---

## Development

For live reload of the interface, keep `scripts/dev-up` running and start Vite in a second terminal. It opens on port 5173. If the app is not on port 5187, set `FSVN_API` to its address first.

```sh
npm run dev --prefix web
```

| Command | Purpose |
| --- | --- |
| `scripts/check` | All tests. Add `server`, `web` or `e2e` to run one part |
| `scripts/verify-restore` | Back up the running demo, restore it elsewhere and compare every table and file |
| `node scripts/eval-draft.mjs` | Score the suggestions on ten made-up sentences. Adds a test job to the demo data |
| `scripts/clean` | List what can be cleaned up. Add `--apply` to delete it |

On 30 December 2026 all tests passed: 152 server tests on PostgreSQL, 38 interface tests and 25 browser tests in Chrome. They use a temporary database, not your demo data.

### Architecture

```mermaid
flowchart LR
    tech["Technician app<br/>React PWA"] --> local[("IndexedDB<br/>on the device")]
    local <-->|"sync when online"| api["API<br/>ASP.NET Core, .NET 10"]
    office["Office app<br/>React"] --> api
    api --> db[("PostgreSQL")]
    api --> files[("Photos and audio<br/>.local/media")]
    api --> docs["PDF, Word, Excel"]
```

```
field-service-VN/
├── server/
│   ├── src/FieldService.Api/   # Business rules, sync, documents, sign-in
│   └── tests/                  # Server tests on PostgreSQL
├── web/
│   ├── src/tech/               # Technician app
│   ├── src/office/             # Office app
│   ├── src/lib/                # Offline storage and sync
│   └── e2e/                    # Browser tests
├── contracts/                  # Shared JSON schema and test data
├── scripts/                    # Start, stop, test, restore, clean
└── docs/                       # Design documents, screenshots, demo video
```

### Troubleshooting

| Symptom | Fix |
| --- | --- |
| `Bản dev đang chạy` | The app is already running. Use the port shown, or run `scripts/dev-down` first |
| `Cài PostgreSQL 16 trở lên` | Install PostgreSQL, or set `FSVN_PG_BIN` to its `bin` folder |
| An error about `__EFMigrationsHistory` on the first run | The new database is still empty. Ignore it if `Sẵn sàng` appears at the end |
| PDF export is unavailable | Install Chrome, or set `Pdf__Browser` to its path |
| Offline data will not open | More than 16 hours have passed since the last connection. Connect and sign in again; unsent data is still on the device |

---

## Limits

- Not tried on a real iPhone or Android phone, or with a real microphone. Phones cannot open the app yet, because that needs HTTPS
- Offline data can still be lost if the browser or operating system clears its storage
- Sending resumes only while the app is open
- No screens yet for managing users, checklists or price lists, and no password reset or two-step sign-in
- No stock control or recurring maintenance schedule. Construction and fire safety forms are not included
- Word and Excel files passed format checks but have not been opened in Microsoft Office

---

## Tiếng Việt

<details>
<summary><strong>Xem bản tiếng Việt</strong></summary>

> **Một phiếu, từ văn phòng tới hiện trường rồi về kế toán, kể cả khi mất sóng.** Phần mềm quản lý phiếu việc cho đội điện lạnh dưới 50 người.

> **Bản thử nội bộ.** Chỉ dùng dữ liệu demo. Cách xử lý thuế, thông báo ghi âm và thời hạn lưu dữ liệu cần người có chuyên môn duyệt trước khi dùng với khách hàng thật.

### Video demo

[Tải video đầy đủ](docs/demo/FieldService-VN-demo.mp4?raw=true) (2 phút 41 giây, 9 MB, có [phụ đề](docs/demo/FieldService-VN-demo.vi.srt)) hoặc [bản dọc 41 giây](docs/demo/FieldService-VN-demo-vertical.mp4?raw=true) (5 MB).

Video kể trọn một ca sửa, từ lúc khách báo lỗi tới lúc hồ sơ về kế toán. Màn hình là ứng dụng thật chạy trên Chrome máy tính với dữ liệu giả. Phần gợi ý mã lỗi trong video là dữ liệu mẫu có nhãn, không phải nhận giọng nói thật.

### Tổng quan

Văn phòng tạo phiếu và giao việc. Thợ làm trên ứng dụng web cỡ màn hình điện thoại, mất mạng vẫn lưu được. Khách ký ngay trên màn hình đó, rồi kế toán nhận một yêu cầu có đủ ngày tháng và số tiền.

```
Yêu cầu dịch vụ (điện thoại, Zalo hoặc trực tiếp, văn phòng nhập tay)
  → Xếp lịch, giao việc, cảnh báo trùng giờ và thiếu chứng chỉ
  → Ghi checklist, số đo, ảnh, ghi âm, vật tư, có mạng hay không đều được
  → Giám sát duyệt báo giá, khách đồng ý hoặc từ chối
  → Làm xong, khách ký đúng nội dung đang xem
  → Kế toán rà soát yêu cầu và ghi số hóa đơn
```

Mọi thứ chạy trên một máy và chỉ nghe ở `127.0.0.1`.

#### Phần đã chạy và phần chưa có

| Phần | Tình trạng |
| --- | --- |
| Phiếu, checklist, ảnh, báo giá, chữ ký, tài liệu | Chạy được với dữ liệu demo |
| Làm khi mất mạng, đồng bộ sau | Chạy được trên Chrome máy tính. Chưa thử điện thoại thật |
| Ghi âm | Ghi và nghe lại được |
| Giọng nói thành chữ | Đã có phần nối, bật bằng `--whisper`, dùng máy chủ whisper.cpp chạy trên cùng máy. Mới thử với máy chủ giả, **chưa thử với model nhận giọng thật** |
| Gợi ý triệu chứng, mã lỗi, serial | Luật cố định, không phải AI. Luật đọc phần chữ của bản ghi nên cần `--whisper`, hoặc `--ai-fixture` để xem dữ liệu mẫu có nhãn. Không bật thì nhập tay |
| Model AI trên máy | Tùy chọn `--ollama`. Model nhỏ đã thử chỉ đúng 5/10 mã lỗi và 1/10 triệu chứng, chưa dùng được |
| Gửi nhà cung cấp hóa đơn | Mô phỏng, không gửi gì ra ngoài |
| Ký trên màn hình | Xác nhận dịch vụ, không phải chữ ký số |

### Tính năng

- **Làm việc ngoại tuyến**: phiếu, ghi chú, ảnh và chữ ký lưu trên máy, tự gửi khi ứng dụng đang mở và có mạng lại
- **Không ghi đè ngầm**: gửi lại nhiều lần vẫn chỉ ghi một lần. Hai máy sửa cùng mục thì máy sau phải chọn
- **Kiểm tra khi giao việc**: trùng giờ, hoặc giao máy có môi chất cho người chưa có chứng chỉ, thì phải ghi lý do
- **Dừng an toàn**: thợ dừng được ngay, chỉ điều phối hoặc chủ đội mới gỡ được
- **Báo giá có phiên bản**: chiết khấu từng dòng, nhiều thuế suất, quy tắc làm tròn cố định. Bản cũ vẫn được giữ
- **Chữ ký gắn với nội dung**: bản đã ký lưu kèm mã kiểm tra, sửa sau đó thì phải ký lại
- **Ghi âm có đồng ý**: chỉ ghi khi người nói đồng ý. Rút đồng ý thì bản ghi và gợi ý lấy từ đó bị xóa
- **Người quyết định**: gợi ý nêu rõ nguồn và chỉ vào phiếu sau khi có người kiểm tra
- **Tách doanh nghiệp**: phiếu, tệp và tài liệu của mỗi doanh nghiệp không mở được từ doanh nghiệp khác

Phiếu công việc, phiếu sự cố, báo giá, biên bản nghiệm thu, phiếu vật tư và phiếu chuyển kế toán đều có bản xem trước A4, PDF và Word. Báo giá, phiếu vật tư và phiếu chuyển kế toán có thêm Excel.

### Cài đặt

Muốn cài hoặc sử dụng cần có văn bản đồng ý của chủ sở hữu, xem [giấy phép](#license).

Cần .NET SDK 10.0.404 hoặc bản vá 10.0.4xx mới hơn, Node.js 24 và Google Chrome. Đã thử trên macOS 15, Apple silicon. Hệ khác chưa thử: cần Bash và PostgreSQL 16 trở lên, đặt `FSVN_PG_BIN` nếu PostgreSQL không có trong `PATH`.

```sh
git clone https://github.com/jtuongdang/field-service-VN.git
cd field-service-VN
scripts/dev-up
```

Mở <http://localhost:5187>. Nếu cổng đó đang bận, script sẽ in cổng khác. Dừng bằng `scripts/dev-down`, dữ liệu vẫn nằm trong `.local`.

### Dùng thử

Các tài khoản demo dùng chung một mật khẩu ngẫu nhiên trong `.local/demo-password`: `chu.doi`, `dieu.phoi`, `giam.sat`, `ky.thuat1`, `ky.thuat2`, `ke.toan`.

1. **Tạo phiếu** bằng `dieu.phoi`, bấm *Tạo phiếu*, rồi giao cho `ky.thuat1`.
2. **Làm việc** bằng `ky.thuat1` trong một hồ sơ trình duyệt khác. Muốn thử mất mạng, chọn *Offline* trong thẻ Network của Chrome DevTools. Tắt Wi-Fi không có tác dụng vì ứng dụng chạy ngay trên máy.
3. **Báo giá phát sinh** bằng `dieu.phoi`, duyệt bằng `giam.sat`, rồi ghi quyết định của khách bằng `ky.thuat1`.
4. **Hoàn thành và ký**: hoàn thành phiếu, cho khách đọc biên bản rồi ký.
5. **Chuyển kế toán** bằng `ke.toan` ở mục *Kế toán*.

### Kiểm thử

Ngày 30/12/2026, `scripts/check` đạt toàn bộ: 152 test máy chủ, 38 test giao diện và 25 ca trên Chrome.

### Giới hạn

- Chưa thử trên iPhone, Android và micro thật. Điện thoại chưa mở được ứng dụng vì chưa có HTTPS
- Dữ liệu ngoại tuyến vẫn có thể mất nếu trình duyệt hoặc hệ điều hành xóa vùng lưu trữ
- Chỉ gửi tiếp khi ứng dụng đang mở. Mở ngoại tuyến được trong 16 giờ kể từ lần có mạng gần nhất
- Chưa có màn hình quản lý người dùng, mẫu checklist, bảng giá, và chưa có quên mật khẩu hay đăng nhập hai bước
- Chưa có tồn kho và lịch bảo trì định kỳ. Chưa có mẫu xây dựng và PCCC
- Tệp Word và Excel đã qua kiểm tra định dạng nhưng chưa mở bằng Microsoft Office

</details>

## Design documents (Vietnamese)

| Document | Content |
| --- | --- |
| [01 Nghiệp vụ](docs/01-nghiep-vu.md) | Market, roles, standard workflow |
| [02 Pháp lý và biểu mẫu](docs/02-phap-ly-va-bieu-mau.md) | Regulations and forms |
| [03 Kiến trúc](docs/03-kien-truc.md) | Architecture and sync protocol |
| [04 Giao diện và in ấn](docs/04-giao-dien-va-in-an.md) | Interface and printing |
| [05 Lộ trình nghiệm thu](docs/05-lo-trinh-nghiem-thu.md) | Roadmap and acceptance tests |
| [06 Vận hành](docs/06-van-hanh.md) | Operation and cleanup |
| [Bản bàn giao Word](Ban-giao-FieldService-VN.docx) | Summary to share with a team |
| [CLAUDE.md](CLAUDE.md) | Working rules for AI-assisted development |

## License

Copyright © 2026 J Tuong. All rights reserved. You may read the source on GitHub. Installing, using, copying, changing or distributing the software needs written permission. See [LICENSE](LICENSE). Third-party components keep their own licenses.
