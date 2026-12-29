# Vận hành và dọn môi trường

## Trước khi chạy

- Đọc quy định tại thư mục cha, ghi trạng thái git, phiên bản công cụ và cổng có sẵn. Tạo run directory .runtime/runs/<run-id> có file định danh và manifest. Ghi duy nhất tài nguyên tự khởi chạy, gồm PID và thời điểm tạo, argv/cwd hoặc project label và container ID, cổng, đường dẫn log và file tạm.
- Dùng loopback cho API, UI, DB và mô hình local. Khi cần điện thoại thật, dùng HTTPS dev được cấp phép, truy cập hạn chế theo mạng thử và kiểm login. Tách database dev/test bằng tên riêng và seed giả. Chọn cổng trống, không giết tiến trình chiếm cổng.
- Tạo dự kiến scripts/dev-up, scripts/dev-down, scripts/check và scripts/verify-restore theo hệ điều hành đang dùng. dev-up ghi manifest trước khi tiếp tục bước sau và có cleanup khi start lỗi. test tạo namespace riêng. DB, media, nội dung xuất có giá trị lưu ở .local ngoài scratch.

## Khi bàn giao

1. Chạy build, test và E2E chốt kết quả. Xuất báo cáo ngắn và minh chứng cần giữ vào thư mục bàn giao. Kiểm thử khôi phục bằng bản sao seed hoặc snapshot dev, dùng DB test riêng. Ghi rõ thời gian khôi phục quan sát được.
2. Sử dụng manifest để dừng frontend server, worker, API, browser automation và DB/container do phiên này khởi chạy. Xác minh PID vẫn có argv, cwd và start-time khớp để tránh PID reuse. Dừng graceful và chờ thoát. Nếu cần terminate lại, chỉ nhắm đúng PID hoặc nhóm tiến trình do runner tạo. Docker dùng project name và label riêng, down giữ volume chứa dữ liệu. Giữ DB dùng chung và tiến trình của người dùng.
3. Liệt kê rồi dọn cache và test artifact tái tạo được có ghi trong manifest, sau khi chép minh chứng. Validate realpath nằm trong run root được phép và kiểm symlink. Có chế độ preview/dry-run nếu viết script. Giữ source, lockfile, môi trường cấu hình, media, DB, file backup và dữ liệu chưa sync. Tránh dọn global cache, pkill theo tên, git clean diện rộng, docker system prune hoặc down -v.
4. Test dọn với thư mục fixture hoặc chế độ dry-run, rồi chạy dọn thật. Sau dọn kiểm PID, socket LISTEN và container label, đối chiếu manifest. Kết quả đạt khi không còn tiến trình của run và file cần giữ khớp kiểm tra. Báo bất kỳ tiến trình thuộc bên khác, lỗi dọn hay dữ liệu chờ nào còn tồn tại.
5. HANDOFF.md ghi lệnh khởi động lại, URL local, cách tạo tài khoản demo an toàn, kết quả từng T01–T10, môi trường, nơi lưu dữ liệu đã đồng bộ/chờ và danh mục việc chưa triển khai. Thông tin xác thực demo sinh ở máy, nhận qua cơ chế riêng hoặc hướng dẫn reset, không chép vào tài liệu.

## Kiểm tra trước pilot thật

Lập inventory dữ liệu và khóa, phân quyền theo tenant, chạy secret scan diff và kiểm format upload, sao lưu có mã hóa bằng công cụ chuẩn và restore drill. Kiểm backup cả metadata và media, chính sách vòng đời audio, file export và tmp. Theo dõi auth fail, pending jobs, retry, lỗi parse và quota theo tenant với request ID, bỏ nội dung dữ liệu cá nhân trong log. Đo p95 thời gian mở phiếu và lưu offline, lượng media/phiếu, throughput khi reconnect và tốc độ sinh PDF nhiều trang. Ưu tiên nén ảnh, thumbnail, keyset pagination, index đúng query, upload retry có giới hạn, job queue có timeout. Ghi benchmark trước và sau tối ưu.
