# Giao việc triển khai FieldService VN

Làm việc từ thư mục chứa tệp này. Triển khai bản thử nghiệm nội bộ HVAC. Đọc README và các mục 01–06 trong docs trước khi sửa mã. Ưu tiên hoàn tất trước 07:00 giờ Việt Nam sáng 30/12/2026 nếu bắt đầu trong đêm đó. Tính ngược từ 07:00, dành 30 phút bàn giao, rồi điều chỉnh phạm vi theo thời gian còn lại. Nếu bắt đầu sau mốc này, dùng ngân sách tối đa 5 giờ 30 phút tính từ lúc bắt đầu và báo giờ kết thúc dự kiến.

## Tự nghiên cứu trong suốt quá trình

- Đây là hồ sơ khởi động. Chủ động tra cứu ngoài tài liệu ở đầu phiên và trước mỗi quyết định chưa đủ căn cứ. Tự kiểm hiện trạng thư mục và công cụ, đọc mã, đọc tài liệu gốc theo phiên bản, tái hiện bằng ví dụ nhỏ và cập nhật giải pháp theo kết quả. Tự quyết các lựa chọn đảo ngược được và ghi lý do. Tiếp tục các phần độc lập khi thiếu quyền, dữ liệu hay tài khoản.
- Tự mở Cổng Chính phủ, Công báo và nguồn bộ/ngành. Đọc văn bản gốc, điều khoản, phụ lục, sửa đổi, thời điểm hiệu lực và chuyển tiếp cho hóa đơn, xác nhận điện tử, dữ liệu cá nhân, AI và mẫu chuyên ngành dự định mở. Lưu số hiệu, điều, trang, link, ngày kiểm, kết luận áp dụng và phần cần người có thẩm quyền duyệt.
- Tự xác minh API và giới hạn trong tài liệu Microsoft, MDN, Dexie, trình duyệt, Postgres và Open XML. Ưu tiên spike cho lỗi dễ chặn tiến độ như C# 10 với SDK hiện hành, lưu blob khi mất mạng, camera/mic trên HTTPS, retry đồng bộ, và font tiếng Việt. Nếu chưa có thiết bị thật, kiểm bằng môi trường có sẵn và ghi giới hạn.
- Tìm thêm ít nhất hai ví dụ quy trình kỹ thuật HVAC từ nguồn có thể truy nguyên như nhà sản xuất, nhà cung cấp hoặc hồ sơ doanh nghiệp được phép dùng. So sánh điểm khác nhau về điều phối, checklist, nghiệm thu và vật tư. Dùng kết quả để đặt câu hỏi pilot, tránh biến ví dụ thành quy định bắt buộc.
- Trong HANDOFF.md hoặc RESEARCH.md, ghi bảng nguồn, điều khoản hoặc API đã đọc, ngày kiểm, kết quả tái hiện, quyết định hoặc phần còn mở. Trích dẫn vị trí cụ thể để người tiếp theo kiểm được. Nếu mạng lỗi, lưu truy vấn cần kiểm, đánh dấu giả định và tiếp tục phần kỹ thuật an toàn.

## Quy tắc thực thi

1. Ghi giờ bắt đầu, phiên bản công cụ, trạng thái repo và các cổng đang dùng. Chốt 1 luồng HVAC thật đơn giản trước. Tạo bộ test cùng lúc với triển khai. Một mốc qua được khi lệnh chạy trả mã thành công và nghiệm thu tương ứng có bằng chứng.
2. Backend ASP.NET Core trên .NET 10 LTS, toàn bộ mã C# dự án đặt LangVersion 10.0. Frontend React + TypeScript + Vite. Điều phối dùng giao diện desktop trên web. Kỹ thuật viên dùng PWA cài được trên điện thoại. IndexedDB + Dexie cho bản sáng. PostgreSQL cho chế độ thương mại. SQLite server chỉ được dùng cho demo một tiến trình khi môi trường thiếu PostgreSQL, ghi rõ các test còn phải chạy trên PostgreSQL.
3. Chạy lần lượt F0 tới F6 trong docs/05-lo-trinh-nghiem-thu.md. Không chờ cấu hình dịch vụ bên thứ ba để hoàn thành đường thủ công, fixture và giao diện. Model adapter, người duyệt và trạng thái chờ dữ liệu là phần của kiến trúc.
4. Dùng bộ dữ liệu giả, chạy localhost theo mặc định. Không ghi khóa vào source hay log. Không gửi ảnh, âm thanh hoặc dữ liệu khách hàng ra ngoài máy khi chưa có cấu hình và phê duyệt. Không tạo repo từ xa, deploy, gọi hóa đơn thật hay đăng ký tài khoản dịch vụ.
5. Chỉ in tài liệu dịch vụ đúng nhãn. Ưu tiên A4 trắng đen, xem trước toàn màn hình hoặc hộp thoại lớn, PDF và Word cùng nguồn dữ liệu. Excel là bảng đối chiếu. Ký trên màn hình là xác nhận dịch vụ theo hồ sơ demo. Yêu cầu hợp thức chữ ký, mẫu PCCC hoặc xây dựng và phát hành hóa đơn nằm sau cổng nghiệm thu riêng.
6. Dành 30 phút cuối để chạy kiểm thử, ghi trạng thái và dọn môi trường. Còn lỗi thì ghi đúng lỗi, lệnh tái hiện và phần đã chạy. Nếu thiếu thời gian, hạ phạm vi theo thứ tự trong lộ trình. Giữ luồng ngoại tuyến, kiểm kiểu, kiểm quyền và khôi phục dữ liệu.
7. Kết thúc bằng HANDOFF.md gồm cách mở lại, các lệnh đã chạy và kết quả, nơi lưu dữ liệu, phần chưa làm, thông tin môi trường và kết quả kiểm tra đã tắt tiến trình. Chỉ dừng tiến trình do phiên này tạo. Dùng danh sách tài nguyên và quy trình an toàn ở docs/06-van-hanh.md.
