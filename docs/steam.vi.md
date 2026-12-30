# Dùng Studio 3.1 với game Steam

[Tải bản Windows x64](https://github.com/TDUmii/BackgroundAutomationStudio/releases/latest/download/BackgroundAutomationStudio.exe) · [Hướng dẫn bằng hình dùng ngoại tuyến](https://github.com/TDUmii/BackgroundAutomationStudio/releases/latest/download/HUONG-DAN.html) · [Bản phát hành và SHA-256](https://github.com/TDUmii/BackgroundAutomationStudio/releases/latest) · [English](../README.md)

Mở `BackgroundAutomationStudio.exe` trên Windows 10 từ bản dựng 19041 hoặc Windows 11. Ứng dụng đã kèm bộ chạy .NET. Nếu giao diện đang là tiếng Anh, bấm **Tiếng Việt** trên thanh công cụ. Nhấn **F1** để xem cách chạy thử, kết nối game và tra phím tắt hiện tại.

![Màn hình mở đầu với nút Mở phòng tập và hai quy trình mẫu](images/bat-dau.png)

Tải thêm **HUONG-DAN.html** nếu muốn xem từng bước bên cạnh Studio. Mở tệp bằng trình duyệt rồi bấm vào mục đánh số để đánh dấu đúng vị trí trên hình. Bạn có thể phóng to ảnh, chuyển giữa 12 chủ đề hoặc đổi ngôn ngữ mà không cần mạng.

## Chạy thử ở Cảng Đêm

1. Bấm **Mở phòng tập** trên màn hình đầu hoặc chọn **Tệp → Phòng tập · Cảng Đêm**. Studio mở một cửa sổ riêng và nạp sáu bước. Bạn không cần cài game hay đăng nhập Steam.
2. Giữ **3 - Game chạy nền (thử nghiệm)** và số lượt chạy là **1**. Bấm **Kiểm tra** để xem lỗi trong quy trình trước khi gửi thao tác.
3. Bấm **Chạy quy trình**. Cabin đi sang phải cho tới khi đèn đổi màu. Viên pin đi qua hai khúc ngoặt. Khi đèn hiệu chuyển cam, Studio nhấp vào đèn rồi đợi màu xanh lá để xác nhận.
4. Chọn bước **Kéo chuột** và bấm **Sửa** để xem hai điểm trung gian. Thử kéo một điểm lệch khỏi đường đi, chạy lại rồi xem bước nào báo lỗi. Dùng **Ctrl+Z** để hoàn tác và chạy từ đầu.

![Phòng tập Cảng Đêm có tín hiệu trên cao, hai khúc ngoặt và đèn đích](images/cang-dem.png)

Bạn có thể che cửa sổ phòng tập bằng cửa sổ khác. Hãy để phòng tập mở và không thu nhỏ. Khi đóng phòng tập, các bước vẫn còn trong trình sửa. Chọn **Mở lại phòng tập** để tiếp tục. Đổi chế độ trong phòng tập chỉ áp dụng cho lần tập này.

### Sáu bước để đối chiếu

Để khôi phục mẫu, mở phòng tập, vào **Mã lệnh** rồi thay nội dung bằng [đoạn mã này](../examples/night-harbor.txt). Nếu đã tự sửa, hãy lưu một bản riêng trước. Các tọa độ bên dưới dành cho Cảng Đêm ở kích thước gốc 720 × 448.

```text
KEY R
WAIT_COLOR #68A5FF 9 240 9000 120 APPEAR 574 120 86 36
WAIT_COLOR #46E6A1 9 240 12000 100 APPEAR 574 120 86 36 HOLD RIGHT
# DRAG_POINT 500 238 242
# DRAG_POINT 1000 384 308
DRAG 93 293 523 251 1500
CLICK_COLOR #FFB53E 8 300 6000 120 LEFT 0 0 589 259 58 58
WAIT_COLOR #46E6A1 9 300 6000 120 APPEAR 589 259 58 58
```

Hai dòng `# DRAG_POINT` thuộc cùng một bước kéo. Sau 500 ms, con trỏ phải đến điểm (238, 242). Sau 1.000 ms, con trỏ đến (384, 308). Toàn bộ đường kéo mất 1.500 ms.

Ở bước thứ ba, Studio tìm một mảng xanh lá liền nhau có ít nhất 240 điểm ảnh trong vùng 86 × 36 bắt đầu tại (574, 120). Nếu chưa thấy, Studio giữ phím mũi tên phải và kiểm tra lại. Khi đạt điều kiện, Studio nhả phím. Nếu đèn đã xanh từ trước thì không cần nhấn. [Đọc thêm về giữ phím khi chờ màu hoặc ảnh](visual-key-waits.md).

## Tạo quy trình cho game của bạn

### 1. Chọn đúng trò chơi

Bấm **Steam** rồi dùng **Ctrl+F** để tìm theo tên hoặc App ID. Có thể gõ tên tiếng Việt không dấu. Khi có nhiều tên gần giống nhau, hãy kiểm tra App ID và dòng **Game đang chọn**. Nếu tìm không ra, xóa bộ lọc rồi bấm **Làm mới** sau khi kiểm tra thư viện Steam.

| Bạn muốn làm gì | Chọn trong Studio |
| --- | --- |
| Chuẩn bị các bước trước khi mở game | **Chỉ chọn game** hoặc phím Enter liên kết game với dự án. Game vẫn đóng. Lưu dự án để giữ lựa chọn. |
| Mở game để ghi, lấy mẫu hoặc kiểm tra cửa sổ | **Mở và kết nối** khởi động game nếu cần. Studio không chạy bước nào. Dự án đã ghim cũng có nút này. |
| Để Studio tự mở game khi bấm Chạy | Bật **Mở game khi chạy nếu đang đóng**. Nếu tắt, bạn cần mở game trước khi chạy. |
| Đợi trình khởi chạy chuyển sang cửa sổ chính | Trong thư viện Steam, đặt **Chờ khởi động (giây)** từ 0 đến 600. Khi vừa mở game, Studio chờ hết khoảng này rồi kiểm tra lại cửa sổ. Chọn 0 để bỏ qua lần chờ và kiểm tra lại. |
| Hủy kết nối đang chờ | Nhấn **Dừng chờ**. Khi kết nối từ cửa sổ chính có thể nhấn **Esc**. Game đã mở vẫn chạy. |
| Giữ nguyên game và cách điều khiển khi chuyển máy | Chọn chế độ 2 hoặc 3 rồi bật **Ghim game và chế độ này**. Khi mở lại dự án, chọn đúng chế độ được yêu cầu. |

Nếu hai bản cài trùng nhau hoặc nhiều AppID dùng chung thư mục, Studio có thể không xác minh được game. Kiểm tra lại ổ đĩa và thư viện Steam. Bạn cũng có thể mở một dự án mới, tự mở game rồi dùng **Chọn cửa sổ**.

### 2. Kiểm tra game có nhận thao tác nền không

- **Chế độ 3** giữ con trỏ cho bạn. Hãy thử một thao tác có kết quả dễ thấy, chẳng hạn đổi mục đang chọn trong menu cục bộ. Kiểm tra cả khi cửa sổ game bị che. Windows nhận thông điệp chưa đủ để biết game đã làm theo.
- **Chế độ 2** dùng bàn phím và con trỏ thật. Dành riêng máy trong lúc chạy. Nếu chuyển sang ứng dụng khác, một thao tác đang giữ có thể bị ngắt. Hãy kiểm tra trạng thái game trước khi tiếp tục.
- Chế độ **1** và **5** thích hợp với cửa sổ ứng dụng thông thường. Chế độ **4** dùng UI Automation và có thể giành tiêu điểm.

Chỉ sử dụng ở nơi cho phép tự động hóa. Chọn chế độ chơi cục bộ hoặc màn thử. Game có thể tự lưu tiến độ, cập nhật kỷ lục hoặc đồng bộ kết quả. Studio không vượt cơ chế bảo vệ của game.

### 3. Ghi một đoạn ngắn

Khi đã kết nối, bấm **Ghi**, thực hiện vài thao tác trong game rồi **Dừng ghi**. Studio chỉ ghi khi cửa sổ đích ở phía trước. Với quy trình đã có bước, hãy chọn nối thêm hoặc thay thế theo mục đích.

| Phím tắt mặc định | Công dụng |
| --- | --- |
| **Ctrl+Shift+F8** | Bắt đầu hoặc dừng ghi |
| **Ctrl+Shift+F9** | Chạy hoặc dừng quy trình, dừng chờ kết nối từ cửa sổ chính |
| **Ctrl+Shift+F10** | Tạm dừng hoặc tiếp tục |

Nhấn **F1 → Phím tắt** để xem tổ hợp đang dùng. Nếu phím Chạy/Dừng đang bận, hãy đổi trong **Cài đặt → Chung** trước khi bắt đầu. Tránh gán phím tắt Studio trùng với tổ hợp chơi game. Ở chế độ 2, bước trùng với phím tắt Studio đã đăng ký sẽ được báo trước khi mở game.

Trong **Cài đặt → Ghi thao tác**, bật **Ghi các khúc rẽ và khoảng dừng khi kéo chuột** nếu cần kéo theo đường cong ở chế độ 2 hoặc 3. Bật **Ghi đường đi con trỏ thật** khi cần ghi chuyển động bình thường ở chế độ 2. Giữ chuột trái ngay tại chỗ từ 250 ms trong chế độ game sẽ tạo một bước kéo có điểm đầu và cuối trùng nhau. Chuột phải hỗ trợ nhấp.

### 4. Chờ dấu hiệu trong game

Bấm **Thêm thao tác** hoặc **Ctrl+K**. Gõ `mau`, `giu phim` hay tên lệnh như `WAIT_COLOR`. Dùng ↑ và ↓ để chọn, Enter để mở trình sửa và Esc để đóng danh sách.

![Tìm không dấu trong bảng Thêm một bước, hiện Chờ màu và Nhấp màu khớp](images/them-thao-tac.png)

Chọn **Chờ màu** hoặc **Chờ hình ảnh**. Dùng công cụ lấy mẫu để chọn một dấu hiệu ổn định, chẳng hạn đèn sẵn sàng. Giới hạn vùng quét quanh dấu hiệu đó rồi kiểm tra kết quả trong trình sửa trước khi chạy. Kiểm tra nhận diện trong trình sửa không gửi phím.

![Cắt mẫu tín hiệu xanh và chọn vùng quét có khoảng đệm trong phòng tập](images/chon-vung.png)

- Bấm dòng tọa độ để nhập vùng thủ công. Bấm dòng thời gian bên dưới để đổi thời gian chờ, chu kỳ quét và số lần xác nhận. Nếu có giá trị sai, nhóm tương ứng sẽ mở khi bạn lưu.
- Khi game chuyển cảnh có đèn lóe lên, đặt **Số lần liên tiếp** là 2 hoặc 3. Một lần quét không đạt sẽ bắt đầu lại chuỗi xác nhận. Khi giữ phím, chọn 1 để nhả ngay ở lần đạt đầu tiên. [Cách dùng và giới hạn](visual-key-waits.md#xac-nhan-lien-tiep).
- Nếu nhiều vị trí có màu giống nhau, thu hẹp vùng quét hoặc dùng ảnh mẫu. Số điểm màu tối thiểu được tính trên một mảng liền nhau.
- Sau khi nhấp, thêm một bước chờ dấu hiệu của màn tiếp theo. Điều này giúp phát hiện lúc game bỏ qua thao tác.
- Nếu nút bấm dịch chuyển khi đổi kích thước, kiểm tra **Co giãn tọa độ**. Khung đen, tỉ lệ màn hình và cách game tự bố trí giao diện có thể làm lệch vị trí. Lấy mẫu lại khi bố cục thay đổi.
- Không kéo hoặc đổi kích thước cửa sổ trong lúc giữ phím. Khi không đọc được khung hình, Studio không coi đó là bằng chứng một dấu hiệu đã biến mất.

### 5. Chạy và tìm lỗi

**Kiểm tra** đọc quy trình, kiểm tra tổ hợp phím và những tọa độ có thể kiểm chứng. Lệnh này không khởi động game hoặc gửi thao tác. Nếu chưa kết nối, nhật ký sẽ cho biết phần kiểm tra nào còn thiếu. **Thử bước này** và **Chạy từ đây một lần** có gửi thao tác thật, mỗi lần thử chỉ chạy một lượt.

Nếu chưa thể chạy, xem lý do ngay phía trên hai nút **Ghi** và **Chạy quy trình**. Bấm tên chế độ ở góc dưới bên phải để trở về phần chọn chế độ. Muốn xem độ phân giải gốc và cách co giãn tọa độ, mở **Cửa sổ và tọa độ** bên dưới **Lịch chạy**.

Trong thẻ **Các bước**, nhấn **Ctrl+F** rồi nhập tên thao tác, ghi chú, màu hoặc số dòng như `#17`. Có thể tìm tiếng Việt không dấu. **Theo dõi bước** tự cuộn tới bước đang chạy và giữ nguyên dòng bạn đang chọn để sửa.

Khi gặp lỗi, mở **Nhật ký chạy → Tới bước lỗi**. Bước chạy 7 có thể nằm ở dòng 8 nếu dòng trước đó bị tắt. Với lỗi trong hàm, Studio đưa bạn về dòng gọi hàm. Hãy kiểm tra trạng thái hiện tại trong game trước khi chạy lại từ giữa.

### 6. Sửa bằng bàn phím

| Phím | Khi dùng trong danh sách bước |
| --- | --- |
| Enter | Mở bước đang chọn để sửa. Trong ô tìm kiếm, Enter và Shift+Enter đi tới kết quả sau hoặc trước. |
| Space | Bỏ qua hoặc bật lại bước. Bước bị bỏ qua vẫn còn trong dự án. |
| Alt+↑ / Alt+↓ | Đưa bước lên hoặc xuống một dòng. |
| Ctrl+D / Ctrl+Z | Nhân bản bước hoặc hoàn tác lần sửa gần nhất. |
| F6 / Shift+F6 | Chuyển vùng theo hai chiều, kể cả khi đang gõ trong thẻ Mã lệnh. |

Studio có bố cục thu gọn đến 800 × 460 điểm ảnh logic. Khi cửa sổ hẹp, lệnh **Xóa tất cả** nằm trong menu **Chỉnh sửa**.

## Chạy thử PICO PARK Classic

Chọn **Tệp → Ví dụ Steam · PICO PARK Classic** để mở bản sao của [quy trình 54 bước](../examples/pico-park-classic-local-1-1.json). Mở ví dụ không tự khởi chạy game.

- Dùng đúng **PICO PARK:Classic Edition**, AppID `461040`, điều khiển mặc định, vùng chơi 1280 × 720 và chế độ **2 - Game ở phía trước**.
- Bắt đầu khi game đang đóng hoặc ở màn hình tiêu đề ban đầu. Mẫu điều khiển hai người chơi cục bộ ở màn 1-1 và có thể làm thay đổi kỷ lục trên máy.
- Trong 28 bước nhận diện màu, ba bước đầu và hai bước cuối yêu cầu 3 lần xác nhận liên tiếp. Các bước điều khiển nhân vật giữ nguyên nhịp. Kiểm tra lại vùng quét khi dùng máy khác. Nếu giao diện, thời gian tải hoặc cấu hình phím khác, quay lại bước báo lỗi và lấy mẫu mới. Không tăng số lượt lặp khi chưa xác nhận một lượt chạy trọn vẹn.

## Khi kết quả khác dự kiến

| Dấu hiệu | Cách xử lý |
| --- | --- |
| Đã liên kết nhưng chưa ghi được | Chọn **Mở và kết nối**. Nếu dự án đã ghim, kiểm tra chế độ được yêu cầu. |
| Game đóng cửa sổ đầu tiên và mở cửa sổ khác | Tăng thời gian chờ khởi động. Sau khi game ổn định, chọn **Kết nối lại game**. |
| Nhật ký ghi đã gửi nhưng game đứng yên | Kiểm tra phản hồi trên màn hình. Nếu game bỏ qua chế độ 3, thử chế độ 2 khi có thể dành riêng máy. |
| Màn hình đen hoặc khung hình không thay đổi | Thử chế độ cửa sổ hoặc không viền, khôi phục cửa sổ và kiểm tra bằng mẫu mới. Một số game không cho phép chụp. |
| Bấm tiếp tục nhưng thao tác vẫn không chạy | Khôi phục cửa sổ đích và đưa game lên trước nếu dùng chế độ 2. Một thao tác giữ đã bị ngắt cần được kiểm tra trước khi chạy lại. |
| Không lưu được vì tệp đã đổi ở nơi khác | Chọn **Lưu thành** một tệp mới rồi so sánh hai bản trước khi quyết định giữ bản nào. |

## Chia sẻ dự án và báo lỗi

Tệp dự án JSON có thể chứa nội dung đã gõ, tổ hợp phím, tên cửa sổ, tọa độ, ghi chú và ảnh mẫu. Xem lại trước khi chia sẻ. Khi chỉ cần báo lỗi, dùng **Nhật ký chạy → Xuất báo cáo**. Báo cáo gồm thống kê, vị trí, thời gian, loại thao tác và tối đa 300 bước gần nhất. Báo cáo không chứa ảnh, chữ đã gõ, tên cửa sổ, tọa độ hay giá trị phím.

Để xem một dự án lạ mà không mở game, ghi hoặc phát lại, mở PowerShell trong thư mục chứa EXE rồi chạy lệnh sau. Đổi tên tệp cho khớp với dự án bạn muốn xem.

```powershell
.\BackgroundAutomationStudio.exe --preview --language vi --open ".\du-an.json"
```

Chế độ này không đăng ký phím tắt toàn cục. Lần lưu đầu sẽ yêu cầu chọn tệp đích cho bản sao.
