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
