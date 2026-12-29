# Kiến trúc và hợp đồng kỹ thuật

## Stack

| Lớp | Chọn | Quyết định triển khai |
|---|---|---|
| API | ASP.NET Core .NET 10 LTS, C# 10, EF Core tương ứng | Modular monolith. API controller hoặc Minimal API khai báo tương thích C# 10. Directory.Build.props đặt LangVersion 10.0 và global.json ghim SDK đã kiểm. |
| Server store | PostgreSQL với Npgsql | Khóa tenant ở query và composite FK. Migration kiểm trên bản sao. Demo SQLite riêng nếu PostgreSQL thiếu, có tích hợp PostgreSQL trước pilot. |
| UI | React, TypeScript, Vite, TanStack Query, React Hook Form | Thiết kế responsive và một bộ component cho điều phối desktop và PWA kỹ thuật. Kiểm kiểu strict và tách cache server khỏi hàng đợi. |
| Ngoại tuyến | Dexie + IndexedDB, service worker cache app shell, Web App Manifest | Chuẩn bị ca khi online, lưu trực tiếp vào DB local. Bản thương mại xem xét React + Capacitor, SQLite thiết bị và kho tệp riêng sau thử nghiệm máy thật. |
| Media | Blob local, adapter kho tệp phía server | Kho local ngoài web root cho demo, S3-compatible/private object storage về sau. Worker xử lý nhịp nhỏ, upload multipart/chunk khi cần. |
| AI | ITranscriber, IImageExtractor, IDraftExtractor | Fixture deterministic, provider local/remote cấu hình riêng. Lưu provenance. Hợp đồng JSON Schema Draft 2020-12. |
| Xuất | HTML/CSS in, PDF qua Chromium runtime đã kiểm, Open XML SDK DOCX/XLSX | Cùng nguồn dữ liệu snapshot. So quyền theo tài liệu và cấm URL tài nguyên tùy ý trong trình render. |
| Test | xUnit + ASP.NET WebApplicationFactory, Vitest, Playwright | Test DB thật khi có, test trình duyệt offline và fixture chỉ dùng cho luồng mô phỏng. |

Nguồn [Vòng đời .NET](https://dotnet.microsoft.com/en-us/platform/support/policy), [Cài đặt phiên bản ngôn ngữ C#](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/configure-language-version), [Capacitor với React](https://capacitorjs.com/solution/react), [Giới hạn lưu trữ web](https://developer.mozilla.org/en-US/docs/Web/API/Storage_API/Storage_quotas_and_eviction_criteria), [Background Sync](https://developer.mozilla.org/en-US/docs/Web/API/Background_Synchronization_API).

## Mô-đun và bảng tối thiểu

Identity gồm tenants, memberships, users, devices. Catalog gồm customers, sites, assets, contracts, checklist_templates, price_list_versions. Field gồm work_orders, assignments, visits, checklist_results, material_movements, attachments. Intake gồm capture_bundles, extraction_runs, field_evidence. Commercial gồm quotes, quote_lines, acceptance_snapshots, acceptance_confirmations, billing_requests. Platform gồm audit_events, sync_operations, change_feed, outbox_messages.

Mỗi tài nguyên nghiệp vụ chứa tenant_id và id client-generated. Mọi tham chiếu liên mô-đun dùng id có phạm vi tenant. Lưu version tăng khi cập nhật aggregate, UTC trên server với IANA Asia/Ho_Chi_Minh khi hiển thị, actor và server_received_at. local_recorded_at do thiết bị báo được giữ để đối chiếu. Dùng optimistic concurrency cho workflow và document. Kho append-only đối với giao dịch đã hạch toán nghiệp vụ. Cảnh báo xung đột khi phần kho hoặc giá thay đổi giữa lúc chuẩn bị và gửi.

## API và giao thức đồng bộ

- GET /api/v1/bootstrap?deviceId=… tải danh mục được phép và phiếu đang giao cùng cursor nhất quán. POST /api/v1/sync/push nhận mảng command kiểu rõ ràng. Mỗi command có opId, entityId, baseVersion, type, capturedAt, dependsOn và payload. Thiết bị xác thực, server lấy tenant và quyền từ session, đối chiếu membership với deviceId đã đăng ký.
- POST trả kết quả từng op theo trạng thái applied, duplicate, conflict, invalid, forbidden hoặc retryable. Duplicate trả lại kết quả đã commit. Cùng opId khác payload trả lỗi. Unique (tenant_id, device_id, op_id), cập nhật entity, audit, nhật ký đồng bộ và outbox trong một transaction. Không ghi terminal retryable cho lỗi tạm thời.
- GET /api/v1/sync/pull?cursor=… đọc trang thay đổi bao gồm tombstone và thu hồi phân công. Server cursor có phạm vi tenant và quyền, kéo theo thứ tự commit ổn định. Tránh cấp sequence rồi commit sai thứ tự bằng tuần tự hóa cấp sequence theo tenant trong transaction hoặc dùng log commit có bảo đảm. Cursor hết hạn trả yêu cầu bootstrap lại và bảo toàn hàng đợi. Áp thay đổi và cập nhật cursor trong một transaction local.
- Client lưu thay đổi và command cùng transaction IndexedDB. Outbox pending → sending → applied hoặc needsAttention. Sau reload khôi phục sending chưa có ACK về pending cùng opId. Gửi theo quan hệ phụ thuộc và chia lô. Backoff có jitter, retry trên mở app, lấy lại focus, có mạng khi app đang chạy hoặc nút Đồng bộ. UI ghi rõ cần mở app nếu hệ điều hành trì hoãn.
- Append ghi chú theo id; sửa metadata theo version; gán người, kết quả checklist, giá, tồn kho và tài liệu ký xử lý xung đột có người duyệt. Màn hình conflict hiển thị bản server và bản của tôi, tạo command mới sau khi chọn. Nếu quyền bị thu hồi, chặn gửi và hiển thị lỗi phù hợp, giữ hoặc xóa dữ liệu cục bộ theo quy trình được duyệt. Tránh cho tenant khác dùng lại vùng cache.
- POST /api/v1/media/init đăng ký id, size, MIME, checksum và quyền tài nguyên. Ghi blob vào IndexedDB rồi mới báo “Đã lưu trên máy”. Tải lại theo phần hoặc retry cùng attachmentId. POST /api/v1/media/{id}/complete kiểm size, loại thật, băm và trạng thái. Chỉ liên kết attachment đủ điều kiện vào phiếu. Chống tên tệp độc, polyglot, ảnh quá lớn, SVG/HTML tải lên, và trả về Content-Disposition phù hợp.
- POST /api/v1/captures/{id}/extract, GET /api/v1/extractions/{id}, POST /api/v1/extractions/{id}/review. Tiếp nhận lệnh khi media sẵn sàng, lưu JSON versioned và lỗi trường. REST cho tạo/giao phiếu, lên phiên bản báo giá, snapshot nghiệm thu và chuyển dữ liệu kế toán. Trả ProblemDetails cho lỗi nghiệp vụ và request ID.
- POST /api/v1/documents/{id}/exports với format được allowlist và version tài liệu. Các tích hợp hóa đơn và ký số tách adapter, HMAC webhook bằng thư viện chuẩn, xác thực timestamp, chống replay và biên nhận chạy lại an toàn.

## Luồng AI và an toàn dữ liệu

Kỹ thuật ghi âm 20 giây, chụp tem, tự nghe/xem lại rồi lưu. Server chuyển giọng Việt thành transcript có timestamp, OCR tem giữ vùng cắt, ghép với taxonomy và lịch sử thiết bị đã được cấp quyền. Model nhận ngữ cảnh tối thiểu và trả JSON theo [schema](../contracts/field-capture.schema.json). Mọi giá trị chưa đủ điều kiện để trống, các gợi ý có nguồn, JSON thừa hoặc sai kiểu bị từ chối. Không lấy giá, thuế, danh tính, mức an toàn hay quyền từ model. Đối chiếu serial với danh mục theo tenant, hiển thị ứng viên để xác nhận nếu trùng. Dữ liệu trong ảnh, OCR và transcript luôn được xem là đầu vào. Worker xử lý không có quyền gọi API nghiệp vụ hoặc tự thực thi nội dung nhận được. Chạy 30–50 ca giọng vùng miền, tiếng ồn, mã kỹ thuật và tem mờ khi có dữ liệu được phép dùng. Đo độ đúng trường, tỷ lệ bỏ trống đúng, tỷ lệ chỉnh tay, độ trễ p95 và chi phí mỗi phiếu. Khi model thiếu hoặc lỗi, chuyển nhập tay và giữ bản thu chờ xử lý.

## Bảo mật và hiệu năng

Session cookie HttpOnly, Secure, SameSite phù hợp, CSRF cho thao tác thay đổi, throttling đăng nhập/tệp, tắt telemetry gửi dữ liệu thô, RBAC và kiểm quyền theo tài nguyên. Mọi media tải qua quyền theo tenant hoặc URL hết hạn ngắn. CSP và escaped text, lưu khóa ở nơi quản lý bí mật. Tách auth offline khỏi phiên online. Offline cho tài khoản đã đăng nhập và tải trước ca, giới hạn cửa sổ theo ca, cảnh báo dữ liệu còn chờ trước đổi tài khoản. Không tuyên bố có thể thu hồi ngay trên máy đang offline. Phiên native có thể dùng secure storage và policy thiết bị. MVP benchmark mục tiêu màn hình đầu dưới 2 giây khi đã cache và thao tác lưu offline dưới 500 ms trên máy thử, ghi kết quả thực. Thêm index tenant + assignee/due/status, tenant + asset/occurred, và keyset pagination. Đặt quota media, giới hạn work queue, không cache toàn bộ tenant.
