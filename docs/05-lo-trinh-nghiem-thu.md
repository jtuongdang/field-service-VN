# Lộ trình triển khai và nghiệm thu

Ngân sách đề xuất khoảng 5 giờ 30 phút. Bắt đầu bằng spike để kiểm được môi trường. Chốt phiên bản phụ thuộc bằng lockfile và lưu lệnh chạy. Cuối mỗi mốc ghi kiểm thử, sửa lỗi chặn luồng rồi vào mốc tiếp.

| Mốc | Thời lượng | Phạm vi và điều kiện qua |
|---|---:|---|
| F0 | 30 phút | Tra độc lập các giả định, kiểm SDK, Node, DB, browser. Khởi tạo solution và web, ghim C# 10, seed 2 tenant, 2 vai trò, 3 thiết bị giả. Healthcheck và build chạy. |
| F1 | 45 phút | Phiếu, lịch, thiết bị, phân công, quyền theo tenant/assignment. Demo tạo và giao phiếu trên desktop, mở được trên giao diện mobile, kiểm API truy cập chéo. |
| F2 | 70 phút | Cache app lần mở đầu, Dexie, local outbox, ghi checklist, nhập tay và lưu đính kèm khi offline. Kiểm reload, mở lại, retry, đồng bộ và xung đột 2 client. |
| F3 | 45 phút | Chụp, ghi âm, JSON Schema, worker fixture và duyệt từng trường. Thử adapter thực nếu runtime có sẵn và có dữ liệu được phép. Thiếu thì giữ fixture có nhãn và đường nhập tay. |
| F4 | 55 phút | Báo giá có version, snapshot nghiệm thu và nét ký xác nhận, preview A4 và PDF. Word và Excel qua Open XML SDK sau khi PDF và luồng chính pass. Chuyển dữ liệu kế toán, không gọi dịch vụ hóa đơn. |
| F5 | 55 phút | E2E đầy đủ, lỗi tệp, bảo vệ quyền, kiểm khôi phục, rà diff, font và bản in. Các đề mục thương mại chuyển backlog có điều kiện nghiệm thu. |
| F6 | 30 phút | Chạy kiểm tra cuối, tạo HANDOFF.md, ghi các giới hạn, dừng tài nguyên phiên làm việc và xác minh không còn listener. |

Nếu trễ, bỏ tối ưu kéo thả, tích hợp ngoài, biểu đồ và các mẫu phụ trước. Giữ F1, F2, luồng nhập tay, giấy nghiệm thu PDF và kiểm tra bàn giao. Word, Excel và adapter thực được ghi đúng là chưa đạt nếu thiếu test. Không công bố thương mại dựa trên lịch làm việc.

## Kịch bản demo

Điều phối tạo phiếu cho “Kho Lạnh Minh họa”, thiết bị HVAC-F01, điều hòa báo lỗi và có rung. Giao kỹ thuật viên đã tải ca. Ngắt mạng, ghi “Máy số một kho A báo E3, rung nhẹ, kiểm tra theo checklist”, chụp ảnh tem giả, nhập xác nhận bằng tay nếu cần, reload và xem lại dữ liệu. Bật mạng, kiểm phiếu chỉ có một cập nhật. Duyệt gợi ý với serial mờ, lập báo giá có vật tư/công, khách đồng ý, kỹ thuật hoàn tất lần làm việc, xem biên bản và ghi nhận ký. Tải PDF, DOCX, XLSX theo khả năng đã test. Kế toán nhận dữ liệu và thấy các mốc đã ghi.

## Ma trận nghiệm thu

| Mã | Điều kiện đạt tối thiểu |
|---|---|
| T01 | Build .NET 10 với LangVersion 10.0, typecheck và build web thành công, seed idempotent. |
| T02 | Tài khoản tenant B lấy phiếu, ảnh, tài liệu hoặc bulk sync của tenant A đều bị từ chối. Kỹ thuật cùng tenant chỉ thấy phần được cấp. |
| T03 | Sau mất mạng và reload, input cùng file vẫn còn. Khi reconnect retry sau ACK thất lạc, chỉ tạo một lần. Kiểm bằng DB, UI và audit. |
| T04 | Hai máy sửa version cũ. Chỉ thay đổi hợp lệ được nhận, phía kia nhận xung đột và có thể xử lý mà không ghi đè ngầm. Kiểm thu hồi phân công và tombstone. |
| T05 | Tệp quá lớn, loại sai, storage đầy, ảnh thiếu nguồn hoặc người dùng từ chối quyền mic đều có thông báo. Đường nhập tay vẫn hoàn tất. |
| T06 | JSON sai kiểu/thừa trường, đầu vào chứa chỉ dẫn đáng ngờ và tem mờ đi vào trạng thái duyệt. Fixture có nhãn. Chỉ tiêu thật ghi riêng. |
| T07 | Báo giá tính đúng 0 đồng, chiết khấu, làm tròn và sửa version. Sau ký, thay đổi snapshot cũ bị từ chối. Lưu được bản mới cần ký lại. |
| T08 | In A4 nhiều trang chữ đen, tiếng Việt đúng, trang không cắt dòng ký. DOCX mở được, XLSX có kiểu số/ngày và escape công thức. File ghi nhãn phù hợp. |
| T09 | Phiếu chuyển kế toán giữ ngày hoàn thành, ngày ký, ngày gửi riêng. Timeout tích hợp mô phỏng đi vào đối soát, tránh gửi trùng. |
| T10 | Dừng theo runbook, chạy lại đọc đúng dữ liệu, kiểm số lượng việc, tệp và chữ ký. Ghi rõ thiết bị, browser và test bị skip. |

## Giai đoạn sau bản sáng

1. Pilot HVAC 2 tuần, kiểm Android và iPhone thật ở khu vực mất mạng, bộ dữ liệu AI được phép, quy trình giá và kho, sao lưu phục hồi, RPO/RTO thực. Xem xét Capacitor khi PWA không đạt độ bền offline yêu cầu.
2. Thương mại giới hạn sau pilot, có kế toán duyệt mapping, pháp lý duyệt mẫu, chữ ký nhà cung cấp và hóa đơn sandbox, MFA, giám sát, quota, backup tự động và quy trình sự cố. Thử migration trên bản sao dữ liệu.
3. Mở rộng bảo trì định kỳ, SLA, lịch nhiều đội, nhập CSV và API. Thí điểm xưởng sửa chữa hoặc vận tải sau khi kiểm nhu cầu riêng. Vận tải dùng lịch bảo trì đội xe ở giai đoạn đầu, không bổ sung điều độ vận tải toàn phần.
4. Mô-đun PCCC và công trình sau khi lập ma trận loại hồ sơ, kiểm mẫu hiện hành với đối tác chuyên môn, nghiệm thu quy trình mẫu và có quyền phát hành rõ ràng.
