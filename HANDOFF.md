# Bàn giao FieldService VN, bản thử nội bộ

Phiên làm việc bắt đầu 01:40 ngày 30/12/2026 (giờ Việt Nam). Kết quả: luồng HVAC chạy trọn từ tạo phiếu, làm việc khi mất mạng, báo giá, khách ký, tới chuyển kế toán. Chưa dùng với khách hàng thật trước khi xong phần "Trước pilot".

## Mở lại

```bash
scripts/dev-up
```

Lần đầu trên máy mới, lệnh này tải PostgreSQL riêng cho dự án (Mac Apple Silicon) và cài gói npm. Mở <http://localhost:5187>. Cần .NET SDK 10.0.404, Node 24, Google Chrome. Hệ khác: cài PostgreSQL 16 trở lên hoặc đặt `FSVN_PG_BIN`.

- `--ai-fixture`: bật dữ liệu mẫu có nhãn cho giọng nói và tem. `--whisper`: chuyển giọng nói thành chữ qua `whisper-server` đang chạy ở `127.0.0.1:8080` (cần `ffmpeg`). `--ollama`: dùng model trên máy. `--no-build`: bỏ qua build.
- Tài khoản: `dieu.phoi`, `ky.thuat1`, `ky.thuat2`, `giam.sat`, `ke.toan`, `chu.doi`; doanh nghiệp thứ hai: `b.dieu.phoi`, `b.ky.thuat`.
- Mật khẩu demo sinh ngẫu nhiên trên từng máy, nằm trong `.local/demo-password`. Muốn đổi: dừng bản dev, xóa `.local/pgdata` và `.local/demo-password` (mất dữ liệu demo), rồi chạy lại.

```bash
scripts/dev-down
```

| Lệnh | Việc |
|---|---|
| `scripts/check` | Toàn bộ test. Thêm `server`, `web` hoặc `e2e` để chạy riêng; `scripts/check e2e -g "T03"` để chạy một ca |
| `scripts/verify-restore` | Sao lưu và dựng lại trên cụm khác, đối chiếu từng bảng và tệp. Cần bản dev đang chạy |
| `scripts/clean` | Liệt kê thứ dọn được. `--apply` để xóa, `--apply --deps` xóa thêm `node_modules` |
| `node scripts/eval-draft.mjs` | Chấm bộ gợi ý bằng câu tổng hợp |

## Kết quả nghiệm thu

Lần chạy cuối `scripts/check`: 67 test backend trên PostgreSQL 18.7, 15 test frontend, 8 ca đầu cuối trên Chrome, tất cả đạt, không bỏ qua ca nào. Một bản clone mới từ GitHub cũng chạy đủ và đạt trong 47 giây.

| Mã | Kết quả | Bằng chứng và giới hạn |
|---|---|---|
| T01 | Đạt | Build C# 10 không cảnh báo, typecheck, build web, seed hai lần không trùng |
| T02 | Đạt | Doanh nghiệp khác bị chặn ở phiếu, ảnh, tài liệu, đồng bộ, cursor. Khóa ngoại ghép chặn ở DB. Đổi tài khoản trên cùng trình duyệt không lộ dữ liệu |
| T03 | Đạt trên Chrome desktop | Rơi ACK thật rồi tải lại: DB, giao diện, nhật ký đều chỉ có một bản ghi, tệp còn nguyên |
| T04 | Đạt | Hai máy sửa cùng mục, máy sau phải chọn. Thu hồi phân công giữ dữ liệu chưa gửi |
| T05 | Đạt một phần | Từ chối micro, tệp sai, quá lớn, hết dung lượng đều có thông báo. Hết dung lượng và từ chối micro là mô phỏng |
| T06 | Đạt phần cấu trúc | JSON sai hoặc thừa trường, chỉ dẫn cài trong nguồn, tem mờ đều vào trạng thái duyệt. Chưa có số đo với giọng nói, ảnh thật |
| T07 | Đạt | 0 đồng, chiết khấu, làm tròn, nhiều thuế suất, phiên bản, ký lại sau sửa. Trigger DB chặn sửa bản chốt |
| T08 | Đạt, chưa mở bằng Office | PDF 4 trang lặp tiêu đề, khối ký liền nhau. Word và Excel qua bộ kiểm Open XML và trình đọc độc lập; chưa mở bằng Microsoft Word, Excel; chưa in giấy |
| T09 | Đạt với cổng mô phỏng | Ngày hoàn thành, ký, gửi tách riêng. Hết thời gian chờ thì tra cứu, không gửi lại |
| T10 | Đạt | Dừng, mở lại đúng số phiếu, tệp, chữ ký. Khôi phục khớp 31 bảng, sao lưu dưới 1 giây, khôi phục khoảng 1 giây với dữ liệu demo |

Tốc độ đo trên máy này, Chrome 159, cỡ màn hình điện thoại: mở lại khi mất mạng 68–79 ms, lưu ngoại tuyến 56–79 ms. Điện thoại thật sẽ chậm hơn.

## Kiến trúc ngắn gọn

- `server/src/FieldService.Api`: ASP.NET Core, EF Core, PostgreSQL. `Domain` giữ luật nghiệp vụ, `Sync` là giao thức đồng bộ, `Papers` dựng tài liệu từ một nguồn cho HTML, PDF, Word, Excel.
- `web/src/tech`: PWA kỹ thuật viên. `web/src/office`: điều phối. `web/src/lib/sync.ts` là hàng đợi và đồng bộ.
- Bản máy chủ trong IndexedDB không bị sửa tại chỗ. Thao tác chờ gửi được chồng lên khi hiển thị, nên bị từ chối thì không để lại dữ liệu sai.
- Khách ký ngoại tuyến trên nội dung do máy dựng. Máy chủ dựng lại từ dữ liệu của mình và chỉ xác nhận khi mã băm trùng.

## Dữ liệu và an toàn

- Tất cả nằm trong `.local` (ngoài git): `pgdata` là cơ sở dữ liệu, `media` là tệp, `keys` là khóa phiên, hai tệp mật khẩu. Sao lưu cả thư mục khi đã dừng.
- Dữ liệu hiện có là dữ liệu giả từ kịch bản demo. Dữ liệu chờ trong trình duyệt test đã mất cùng hồ sơ tạm của trình duyệt.
- Mọi dịch vụ chỉ nghe ở 127.0.0.1. Không gọi ra ngoài khi chạy. Chưa đăng ký tài khoản dịch vụ nào.
- Repo GitHub đang **công khai**. Đã quét, không có mật khẩu hay khóa. Hồ sơ kinh doanh trong `docs` và tệp Word cũng công khai theo.

## Chưa làm

- Thử trên iPhone và Android thật, HTTPS cho điện thoại, micro thật, ngắt mạng lâu, hệ điều hành thu hồi bộ nhớ.
- Thử chuyển giọng nói với model thật và giọng thợ thật: phần nối đã có (`Intake/Speech.cs`), mới kiểm với máy chủ giả. Đọc tem thật. Cổng hóa đơn và chữ ký số thật; bảng `outbox_messages` để sẵn, chưa có tiến trình đọc. Khi có cổng thật phải gửi ngoài giao dịch.
- Màn hình quản trị người dùng, mẫu checklist, bảng giá, chứng chỉ (hiện qua seed); quên mật khẩu, MFA.
- Dọn `change_feed`, `sync_operations` theo thời gian; mã hóa bản sao lưu; quy trình yêu cầu của chủ thể dữ liệu và báo sự cố 72 giờ.
- Kéo thả lịch, tồn kho, bảo trì định kỳ, mẫu xây dựng và PCCC (khóa tới khi có người có chuyên môn duyệt).

## Trước pilot

1. Kế toán duyệt cách hiểu Điều 9 Nghị định 254, thuế suất, cách phân loại khoản thu.
2. Người phụ trách pháp lý duyệt thông báo ghi âm, thời hạn lưu, điều khoản khách chấp nhận nét ký, hồ sơ phân loại AI. Nguồn ở [RESEARCH.md](RESEARCH.md).
3. Thử máy thật theo T03–T05, rồi mới nhập dữ liệu khách.
4. Quyết định để repo công khai hay riêng tư.

## Môi trường

macOS 15 (Darwin 24.6, arm64), .NET SDK 10.0.404, Node 24.7.0, PostgreSQL 18.7, Chrome 159. Không khởi động Docker. Ollama trên máy là của người dùng, chỉ gọi để thử và không dừng.

## Trạng thái khi bàn giao

- API và PostgreSQL của phiên đã dừng theo PID trong manifest. Hai tiến trình biên dịch nền của .NET còn sót đã dừng riêng, script đã sửa để không để lại nữa. Kiểm lại: không còn tiến trình, cổng hay thư mục tạm của dự án.
- Còn nghe trên máy là ứng dụng của người dùng (Claude, Ollama, macOS), không đụng tới.
- Đã dọn bản build, `node_modules`, log và kết quả test: 433 MB còn khoảng 150 MB, phần lớn là PostgreSQL (78 MB) và dữ liệu demo (66 MB). `scripts/dev-up` tự cài lại phần thiếu.
