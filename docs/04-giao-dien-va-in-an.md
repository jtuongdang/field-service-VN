# Giao diện và in ấn

## Thiết kế màn hình

Giao diện ứng dụng hiện trường ưu tiên đọc nhanh dưới ánh sáng ngoài trời. Nền trắng hoặc xám nhẹ, chữ gần đen, xanh đậm cho thao tác chính, hổ phách cho chờ xử lý, đỏ cho lỗi có nhãn. Dùng Be Vietnam Pro hoặc system font có đầy đủ dấu Việt, cỡ thân 16 px trên điện thoại và 14–15 px trên desktop, chữ số tabular cho bảng, độ tương phản WCAG AA. Vùng bấm tối thiểu 44 × 44 px trên mobile. Có focus rõ, nhãn aria cho nút icon, điều hướng bàn phím và hiển thị lỗi tại trường.

- **Điều phối desktop.** Thanh trái gồm Lịch, Phiếu, Thiết bị, Báo giá, Kế toán. Header có ngày, tìm kiếm, trạng thái đồng bộ và tên đội. Lịch ngày/tuần theo kỹ thuật viên, song song danh sách việc chưa phân công. Có nút phân công với bàn phím, kéo thả là cải tiến sau. Bảng phân trang, giữ bộ lọc. Bấm mở chi tiết dạng hộp thoại lớn có ESC và trả focus. Có chế độ lịch dạng danh sách cho màn nhỏ.
- **Kỹ thuật viên.** Mở vào Hôm nay, hiển thị ca tải sẵn và số phiếu chờ đồng bộ. Mỗi thẻ có giờ, nơi, thiết bị, hành động kế tiếp. Trong phiếu có ba nút to **Nói**, **Chụp**, **Nhập tay**, checklist theo nhóm, trường dễ sửa. Không yêu cầu quyền mic/camera ngay khi vào. Show lỗi quyền, hỗ trợ tải tệp, kiểm thời lượng/MIME thực, có dừng và nghe lại.
- **Duyệt gợi ý.** Hai vùng trên desktop hoặc hai tab trên mobile. Một vùng xem nguồn, vùng kia chỉnh các trường. Dấu “Cần kiểm tra” gắn với từng trường. Nút “Lưu vào phiếu” chỉ chạy khi người dùng duyệt và kiểm dữ liệu.
- **Xác nhận khách hàng.** Xem bản chốt ngay trước ký. Tên, vai trò, lý do từ chối và thay thế cho màn hình chữ ký. Chữ ký nháp được xoá dễ dàng. Nếu offline, giao diện phân biệt “Đã ghi nhận trên máy” với “Đã đồng bộ và xác nhận”.
- **Đồng bộ.** Banner ngắn khi offline. Hiển thị số bản nháp chờ, lần đồng bộ cuối, tệp lỗi, tiến độ gửi và tùy chọn thử lại. “Đã lưu trên máy” chỉ hiện sau khi ghi durable vào storage trình duyệt thành công. Nếu dung lượng thiếu, báo rõ và giữ nguyên bản hiện có.

Wireflow điện thoại: Hôm nay → Mở phiếu → Ghi nhận → Duyệt dữ liệu → Hoàn thành việc → Xem biên bản → Khách xác nhận → Đồng bộ. Wireflow desktop: Lịch → Tạo phiếu → Giao kỹ thuật → Duyệt chi phí → Chốt báo giá → Duyệt bản nghiệm thu → Chuyển kế toán.

## Danh mục bản in

| Mẫu | Mục cần có | Hành vi |
|---|---|---|
| Phiếu công việc | Số phiếu, khách, địa điểm, thiết bị, hạng mục, lịch, người thực hiện | Nội bộ hoặc bản giao kỹ thuật. Ẩn cột giá theo quyền. |
| Phiếu ghi nhận sự cố | Thời gian, triệu chứng, mã lỗi, dấu vết và ảnh chọn, hướng xử lý đã duyệt | Đính kèm nguồn có chọn lọc, hạn chế ảnh chứa người. |
| Báo giá dịch vụ | Nhà cung cấp, khách, hiệu lực, loại dịch vụ, dòng vật tư/công, thuế theo cấu hình, tổng, điều kiện thanh toán và bảo hành | In đúng version đã chọn. Gắn DỰ THẢO trước duyệt. |
| Biên bản hoàn thành và xác nhận dịch vụ | Phiếu/hợp đồng liên quan, vị trí, thiết bị, thời gian, phạm vi hoàn thành, kết quả, bảo lưu, phụ lục, đại diện các bên | Bản snapshot có người xác nhận và phương thức. In chữ ký theo quyền và điều kiện. |
| Phiếu vật tư | Mã phiếu, kho hoặc kíp, mã hàng, đơn vị, số lượng dùng/trả, người giao nhận | Đối chiếu sự kiện đã xác nhận. |
| Phiếu chuyển dữ liệu lập hóa đơn | Bên mua, dữ liệu thuế cần xác minh, danh mục dịch vụ, mốc nghiệp vụ, số tiền, tham chiếu hồ sơ | Nhãn “Dữ liệu chuyển kế toán”. Excel dùng để đối chiếu. |

## Quy cách và kiểm in

Ưu tiên giấy A4 dọc, nền trắng, chữ và đường kẻ đen, không tô nền bảng. Mặc định Times New Roman 12 pt cho văn bản dịch vụ nếu font có giấy phép và hiện diện, fallback serif đã test tiếng Việt. Lề ứng dụng 20 mm bốn cạnh với ngoại lệ cho mẫu chuyên ngành. Tiêu đề, tên mục và tổng tiền được in đậm có chủ đích. Mỗi tài liệu có số trang, mã, phiên bản, thời điểm phát hành. Footer gọn. Lặp tiêu đề bảng, ngắt dòng dài, tránh chia khối ký. Ảnh ở phụ lục có chú thích, có tùy chọn chuyển xám khi in. Không chụp HTML màn hình thành tài liệu. Escape dữ liệu chèn vào template và chống công thức từ ô Excel.

Xem trước desktop bằng hộp thoại lớn hoặc cửa sổ riêng. Toolbar có trang, zoom, In, PDF, Word, Excel theo mẫu. PDF từ trang xem trước hoặc backend renderer dùng snapshot và template version giống nhau. Word là bản chỉnh sửa, đánh dấu bản sao khi đã phát hành dưới dạng PDF. Excel lưu ngày và số ở kiểu cột phù hợp. Không dùng Excel để thay biên bản ký. Test ít nhất bộ tiếng Việt dài, >2 trang, bảng có cell dài, ảnh dọc/ngang, không ảnh, không có chữ ký, dấu ký kéo sang trang và quyền không được xem.
