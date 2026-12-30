# Giữ phím khi chờ màu hoặc ảnh

Trong chế độ game 2 hoặc 3, bạn có thể giữ một phím hoặc tổ hợp khi chờ một dấu hiệu xuất hiện hay biến mất. Để trống ô phím nếu bạn chỉ muốn quan sát. Tính năng này chỉ áp dụng cho `WAIT_COLOR` và `WAIT_IMAGE`. Thử nhận diện trong trình chỉnh sửa không gửi phím.

Ví dụ dưới đây giữ Shift và W khi chưa thấy đủ 16 điểm màu liền nhau. Studio kiểm tra lại sau mỗi 100 mili giây, tối đa 5 giây kể cả lần kiểm tra đầu.

```text
WAIT_COLOR #FFCC22 12 16 5000 100 APPEAR 0 0 0 0 HOLD SHIFT+W
```

Với ảnh, đặt `HOLD` và tổ hợp ngay sau bốn số vùng quét, trước tên ảnh trong ngoặc kép. Giữ nguyên dữ liệu PNG Base64 do trình chỉnh sửa tạo. Trong mẫu cú pháp sau, `<PNG_BASE64>` đại diện cho dữ liệu đó.

```text
WAIT_IMAGE 90 4000 150 DISAPPEAR 0 0 0 0 HOLD W "marker.png" <PNG_BASE64>
```

- Studio quét trước khi nhấn phím. Nếu điều kiện đã đúng, bước này kết thúc mà không nhấn phím. Nếu chưa đọc được khung hình hợp lệ, Studio không nhấn phím và không coi đó là dấu hiệu đã biến mất.
- Thời gian chờ phải lớn hơn chu kỳ quét. Nếu sau khi kiểm tra ban đầu không còn đủ thời gian cho một chu kỳ, Studio dừng trước khi nhấn phím.
- Khi đã nhấn phím, một khung hợp lệ thỏa điều kiện là đủ để nhả. Hãy thử trước vùng quét, mức sai số và ảnh mẫu. Chọn vùng hẹp quanh dấu hiệu cần theo dõi giúp tránh nhận nhầm màu hoặc hình tương tự.
- Nếu không đọc được ảnh trong lúc giữ, Studio nhả phím và dừng bước. Mỗi lần nhận diện khi đang giữ có giới hạn 6 giây, đồng thời vẫn chịu giới hạn thời gian chung của bước.
- Dừng, tạm dừng, mất cửa sổ, thay đổi trạng thái hoạt động của cửa sổ game, thay đổi nơi nhận phím, di chuyển hoặc đổi kích thước cửa sổ đều ngắt thao tác. Studio không tự giữ lại khi bạn tiếp tục. Hãy kiểm tra game trước khi chạy lại.
- Trong chế độ 2, cửa sổ game phải ở phía trước. Chế độ 3 gửi thông điệp đến đúng nơi nhận phím ban đầu. Một số game có thể bỏ qua thông điệp nền. Khớp hình ảnh chỉ xác nhận điều kiện đã xuất hiện trên khung hình.
- Không dùng `# CONTINUE_KEYS` hoặc `# WITH_KEYS` cho bước chờ. Mỗi bước chờ tự kiểm tra lại điều kiện trước khi nhấn.

## Holding keys during a visual wait

Game modes 2 and 3 support one optional `HOLD` chord after the search rectangle on `WAIT_COLOR` or `WAIT_IMAGE`. For images it precedes the quoted template name and the original PNG Base64 data. The color example above is complete. The image example uses a placeholder for the editor-generated PNG. Omit the clause for the original observation-only behavior.

Studio checks a valid frame before pressing any keys. A satisfied precheck sends no input. A transiently unusable precheck can be retried within the timeout. Missing, blocked and blank frames never prove disappearance. The timeout includes the precheck and must exceed the polling interval. A held wait saved in a project must specify the timeout explicitly. If less than one polling interval remains after prechecking, playback stops without pressing a key.

After key-down, the first valid matching frame releases the chord. A second confirmation could extend the movement beyond the target. Check the template, tolerance and region in the editor before running. A failed observation after key-down aborts the step. While keys are held, the earlier of the overall deadline and a six-second limit on the current scan applies. A blocked native matcher cannot delay key release or dispatch a later action.

Stop, pause, a change in the game's active state, loss of the target or keyboard recipient, movement or resizing interrupts the gesture. Resume does not press the chord again. Held waits cannot be linked to previous or subsequent key gestures. Mode 2 requires foreground focus. Mode 3 posts to the original game recipient, which can ignore background input. An observed match establishes the visual condition only. If Windows rejects cleanup twice, Studio reports the release failure for manual attention.

<a id="xac-nhan-lien-tiep"></a>
## Xác nhận liên tiếp

Một nút vừa hiện trong lúc chuyển màn có thể biến mất trước khi bạn kịp nhấp. Trong bước chờ hoặc nhấp theo màu hay ảnh, mở dòng tóm tắt thời gian bên dưới vùng quét rồi đặt **Số lần liên tiếp** từ 2 đến 5. Mặc định là 1. Trong thẻ Mã lệnh, đặt `# CONFIRM 3` ngay trước bước cần xác nhận. Ví dụ sau thay cho bước nhấp đèn màu cam trong phòng tập Cảng Đêm.

```text
# CONFIRM 3
CLICK_COLOR #FFB53E 8 300 6000 120 LEFT 0 0 589 259 58 58
```

- Mỗi lần phải có kết quả hợp lệ. Quét không đạt, không chụp được, đổi kích thước hay tạm dừng sẽ làm mất chuỗi đang tích lũy. Khi chờ biến mất, từng lần quét phải quan sát được một khung hợp lệ không còn mục tiêu.
- Khi nhấp, tâm ở mỗi lần quét phải nằm trong khoảng ±4 điểm ảnh theo từng trục so với tâm đầu tiên. Nếu tâm đi xa hơn, Studio bắt đầu lại ở vị trí mới. Lần xác nhận cuối cung cấp vị trí nhấp.
- Với 3 lần quét cách nhau 120 ms, cần hơn 240 ms cộng thời gian chụp và xử lý. Toàn bộ chuỗi dùng chung một thời gian chờ. Nếu không đủ, hãy xem số lần liên tiếp tốt nhất trong thông báo lỗi.
- Khi giữ phím, Studio chỉ chấp nhận 1 lần. Muốn kiểm tra tiếp sau khi nhả, hãy thêm một bước chờ riêng với 2 hoặc 3 lần xác nhận. Nút kiểm tra trong trình sửa xem một ảnh tại thời điểm thử.
- Các lần chụp riêng biệt có thể nhận lại cùng nội dung nếu game ngừng vẽ. Tránh dùng hàng loạt ảnh giống nhau để suy ra rằng game vẫn đang chạy. Khi đưa mã sang máy khác, dùng Studio 3 có hỗ trợ chỉ thị này. Các phiên bản cũ có thể bỏ qua dòng bắt đầu bằng `#`.

## Consecutive checks

Expand the timing summary under the search region and set **Checks in a row** to 2–5, or place `# CONFIRM 3` before a `WAIT_IMAGE`, `WAIT_COLOR`, `CLICK_IMAGE` or `CLICK_COLOR` step. The example above replaces the amber click in Night Harbor. A single observation remains the default. A miss, unavailable frame, observed resize or pause resets the count. Disappearance requires consecutive valid frames without the target.

For clicks, each center must stay within 4 client pixels per axis of the **first** qualifying center. A move outside that area starts a new sequence. The final observation supplies the click location. Use a tight search region. Repeated captures can show the same pixels when the game stops rendering.

All observations share one timeout. Allow more than `(checks − 1) × scan interval` plus time for capture and matching. The editor tests a single snapshot. When holding keys, use one observation for immediate release, then a separate passive wait for confirmation. Use a version of Studio that supports the directive on every machine. Older parsers may treat it as a comment.
