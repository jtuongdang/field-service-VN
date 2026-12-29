# Nghiệp vụ và thị trường

## Thị trường cần xác minh

Decision Lab theo dõi Zalo trong nhóm nền tảng người Việt sử dụng. FastWork mô tả yêu cầu dịch vụ bị phân tán qua Zalo, Messenger và cuộc gọi. DTCSoft công bố ca xử lý phiếu bảo trì, ảnh gửi qua chat và lịch sử thiết bị thiếu ở đội hiện trường. Các nguồn của nhà cung cấp mô tả vấn đề và tính năng họ bán. Chưa có dữ liệu từ các nguồn này để kết luận toàn bộ đội dưới 50 người điều phối qua Zalo hoặc ước lượng quy mô thị trường.

| Sản phẩm tham chiếu | Bằng chứng công khai | Hàm ý kiểm thử |
|---|---|---|
| FastWork FSM | Lịch, giao việc, điều phối nhân sự, theo dõi tiến độ | Điều phối là tính năng nền. Đo phần tiết kiệm thao tác từ ghi âm và duyệt nháp. |
| DTCSoft | Checklist, ảnh, ký, QR và hoạt động nơi mất kết nối | Ngoại tuyến và ký đã có đối thủ. Chứng minh dữ liệu còn nguyên sau tắt app và gửi lại. |
| SpeedMaint | Tài sản, bảo trì định kỳ, tồn kho, KPI | Tập trung đội dịch vụ HVAC nhỏ phục vụ nhiều địa điểm và xuất hồ sơ cho khách. |

Nguồn [Decision Lab](https://www.decisionlab.co/decision-lab-connected-consumer-q2-2025), [FastWork FSM](https://fsm.fastwork.vn/), [DTCSoft](https://dtcsoft.vn/projects/app-ky-thuat-hien-truong/), [SpeedMaint](https://speedmaint.com/viglacera-ung-dung-speedmaint-cmms-nang-cao-hieu-qua-quan-ly-thiet-bi/).

## Phân khúc và giả thuyết pilot

Khởi đầu với HVAC bảo trì và sửa thiết bị theo hợp đồng. Phỏng vấn 5 chủ đội và 8 kỹ thuật viên, lấy mẫu tối thiểu 30 phiếu qua pilot 2 tuần. Đo median thời gian từ mở phiếu tới lưu bản ghi, tỷ lệ đầy đủ trường, số lần gọi hỏi lại, thời gian từ hoàn tất tới kế toán nhận đủ dữ liệu và số phiếu mất khi ngắt mạng. Mục tiêu đề xuất gồm ghi nhận dưới 60 giây, zero thất lạc trong các ca khôi phục đã thử, trên 90% phiếu đủ dữ liệu nghiệm thu. So với chính quy trình đang dùng của từng đội. Gói thương mại thử nghiệm tính theo doanh nghiệp và số kỹ thuật viên hoạt động, thêm hạn mức phút audio/ảnh. Xác thực giá qua pilot và đo chi phí xử lý theo phiếu trước khi định giá.

## Vai trò và phạm vi quyền

- Chủ đội cấu hình doanh nghiệp, mẫu, bảng giá, chính sách và quyền. Xem nhật ký.
- Điều phối tiếp nhận, xếp lịch, gán người, giao lại, duyệt phát sinh và điều chỉnh lịch có lý do.
- Kỹ thuật viên xem phiếu được giao, ghi lại hiện trường, đính kèm, gửi nháp và thu xác nhận theo quyền được cấp.
- Giám sát phê duyệt báo giá và phát hành hồ sơ dịch vụ. Kế toán rà soát, chuyển yêu cầu hóa đơn và đối soát.
- Đại diện khách xem đúng bản chốt để xác nhận. Bản sáng ký tại chỗ trên máy kỹ thuật viên, lưu tên, vai trò và ý chí xác nhận.

## Luồng chuẩn

1. Tiếp nhận từ điện thoại, Zalo hoặc trực tiếp bằng thao tác nhập tay. Chọn khách, địa điểm, thiết bị, mức độ, khung giờ. Ghi mã nguồn nếu có. Chỉ tích hợp Zalo OA chính thức ở giai đoạn sau, giữ phương án gửi liên kết do người vận hành thực hiện.
2. Tạo phiếu và phân công. Kiểm trùng khung giờ và khả năng kỹ thuật, điều phối được phép ghi lý do ngoại lệ. Kỹ thuật tải gói ca làm gồm phiếu, checklist, vật tư thường dùng, thiết bị và địa chỉ cần thiết.
3. Tới nơi mở QR hoặc tìm thủ công. Ghi triệu chứng, đo đạc có đơn vị, checklist, ảnh trước/sau, giọng nói và vật tư thực dùng. Cờ dừng công việc khi điều kiện mất an toàn, chuyển điều phối hoặc người có chuyên môn.
4. Nếu cần chi phí phát sinh, lập báo giá phiên bản mới, áp bảng giá hiệu lực và giá đã duyệt. Khách chấp nhận hoặc từ chối một phiên bản cụ thể. Cho phép ghi lại bằng chứng khách duyệt. Có nhánh bảo hành miễn phí hoặc tính theo hợp đồng. Chênh lệch khối lượng/chi phí phải có phê duyệt trước khi phát hành.
5. Hoàn thành phần việc, lập snapshot và xem trước biên bản. Khách xác nhận hoặc ghi lý do từ chối. Sửa nội dung sau xác nhận tạo phiên bản mới, cần xác nhận lại. Ghi thời điểm hoàn thành nghiệp vụ kể cả khi còn chờ ký hoặc thu tiền.
6. Kế toán rà soát dữ liệu người mua và nghĩa vụ thuế, tiếp nhận yêu cầu hóa đơn, đối soát với nguồn phát hành. Đóng việc theo điều kiện nghiệp vụ doanh nghiệp. Lịch sử thiết bị nối tới phiếu, vật tư, biên bản và điều chỉnh.

## Trạng thái và điều kiện

Trạng thái phiếu New → Scheduled → Assigned → InProgress → WorkCompleted → Closed. WaitingApproval hoặc WaitingParts là trạng thái chờ có lý do và đường quay lại InProgress. Canceled yêu cầu quyền, lý do và tác động kho được đối soát. Reopen tạo lần xử lý mới có liên kết thay vì sửa bản đã chốt.

Báo giá có Draft, Approved, Accepted, Rejected, Superseded. Biên bản có Draft, PendingSync, Confirmed, Rejected, Superseded. Yêu cầu hóa đơn có Draft, ReadyForReview, Approved, Submitted, Issued, NeedsReconciliation, Failed, Canceled. Giữ ba vòng đời này độc lập với phiếu. Timesheet, checklist và vật tư thuộc lần thực hiện công việc. Lưu chứng từ kho dạng giao dịch nhập/xuất/hoàn trả bằng bút toán đối ứng. Chế độ demo chỉ ghi sử dụng và đối chiếu, chưa cam kết tồn thực tế.

Mỗi gói dữ liệu có nguồn, người nhập, ngày sự kiện, ngày máy chủ nhận và nhật ký chuyển trạng thái. Tiền dùng decimal, VND, quy tắc làm tròn có version, lưu tỷ lệ và cơ sở tính thuế được kế toán duyệt. Tách ngày thực hiện, ngày tính thuế, ngày ký và ngày đồng bộ. Thiết bị có mã nội bộ và QR ổn định, serial có thể trống, phát hiện gần trùng theo địa điểm và model. Dữ liệu bị khóa khi là thành phần của một chứng từ đã phát hành.
