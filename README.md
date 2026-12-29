# FieldService VN

Hồ sơ thiết kế và bàn giao triển khai sản phẩm điều phối đội dịch vụ hiện trường dưới 50 người. Tên FieldService VN là tên làm việc. Hồ sơ hướng tới bản thử nghiệm nội bộ HVAC có thể trình diễn trên máy phát triển và thiết bị thật khi có sẵn.

1. Mở [CLAUDE.md](CLAUDE.md) để giao việc và chạy theo thứ tự.
2. Đọc [Nghiệp vụ và thị trường](docs/01-nghiep-vu.md) và [Quy định và biểu mẫu](docs/02-phap-ly-va-bieu-mau.md).
3. Dùng [Kiến trúc và hợp đồng API](docs/03-kien-truc.md), [Giao diện và in ấn](docs/04-giao-dien-va-in-an.md) làm đặc tả.
4. Dùng [Lộ trình và nghiệm thu](docs/05-lo-trinh-nghiem-thu.md) và [Vận hành và dọn môi trường](docs/06-van-hanh.md) để bàn giao.
5. Mở [Bản bàn giao Word](Ban-giao-FieldService-VN.docx) để đọc tóm tắt hoặc chia sẻ trong nhóm.

Mốc nghiên cứu 30/12/2026 theo giờ Việt Nam. Bản Word tóm tắt quyết định. Bộ Markdown và hợp đồng JSON là bản dùng để triển khai.

**Phạm vi bản sáng** gồm giao phiếu HVAC, ghi nhận ngoại tuyến, dự thảo từ đầu vào giọng nói và ảnh, báo giá, xác nhận nghiệm thu, bản in A4 và chuyển yêu cầu hóa đơn cho kế toán. Mẫu nhập liệu thủ công là đường chạy bắt buộc. Kiểm thử có fixture để chạy lặp lại. Model thật chỉ được chấm đạt khi chạy bằng đầu vào thật đã được phép dùng.

**Trạng thái hiện tại** là bản thử nội bộ chạy được trên máy phát triển. Cách mở, kết quả kiểm thử và phần chưa làm nằm trong [HANDOFF.md](HANDOFF.md). Nguồn pháp lý và kỹ thuật đã kiểm nằm trong [RESEARCH.md](RESEARCH.md). Ảnh màn hình và biên bản mẫu ở [docs/minh-chung](docs/minh-chung).

```bash
scripts/dev-up
```
