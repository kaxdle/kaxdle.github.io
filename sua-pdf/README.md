# SuaPDF

Phần mềm nhỏ cho Windows, chỉ làm một việc: sửa chữ và ảnh có sẵn trong file PDF. Sửa được chữ chéo, chữ nằm dưới lớp
phủ, và cả lớp phủ (ảnh, khung màu, watermark, con dấu). Ảnh thì thay, co giãn, xoay góc màu được. Mỗi file nằm ở một tab.
Giao diện tiếng Việt, giải nén là chạy.

Cách dùng xem trong [HUONG-DAN.txt](HUONG-DAN.txt).

## Vì sao chữ không bị nhảy hay đổi font

Nhiều chương trình dựng lại cả đoạn hay cả trang khi sửa. SuaPDF chỉ thay đúng những lệnh vẽ của dòng được sửa, còn lại
giữ nguyên. Thứ tự các lớp vì vậy không đổi, chữ dưới lớp phủ sửa xong vẫn nằm dưới.

- Chữ mới dùng lại font nằm trong file. Font đó thiếu chữ nào thì tìm đúng font ấy trên máy, không có nữa thì mới mượn
  font có bề rộng chữ gần nhất và báo cho người dùng.
- Dòng canh trái, giữa, phải hay đều hai bên được nhận ra từ các dòng xung quanh, nên mép cần đứng yên sẽ đứng yên.
- File đã bị phần mềm khác làm hỏng thì có “Chép định dạng”, “Dàn lại chữ” và “Vẽ lại ký tự bị mất”.
- Ảnh JPG thay vào không bị nén lại nên không giảm chất lượng; thông tin máy ảnh ghi kèm, như nơi chụp, thì bỏ. Ảnh cũ
  và những gì không còn dùng tới không nằm lại trong file.

## Vì sao ít bị Defender nghi ngờ

- Không nén hay mã hoá file exe, không tự giải nén ra thư mục tạm, không cài dịch vụ, không ghi registry, không dùng mạng,
  không xin quyền quản trị. Chỉ ghi vào thư mục của file PDF được lưu.
- Khi mở thêm file từ Explorer, bản chạy sau chỉ gửi tên file cho cửa sổ đang mở (`WM_COPYDATA`) rồi tắt.
- Dùng .NET Framework 4.6 có sẵn trong mọi Windows 10 nên không phải kèm theo gì ngoài `pdfium.dll`.
- Mỗi lần mã thay đổi, GitHub Actions chạy thử chương trình khi Defender bật hết các lớp bảo vệ như trên máy ở nhà, rồi
  quét lại bản đóng gói. Có mẫu thử để chắc rằng Defender đang canh thật.

Không ai bảo đảm được một file chưa có chữ ký số sẽ không bao giờ bị cảnh báo. SmartScreen vẫn có thể hỏi ở lần chạy đầu
nếu file được tải từ mạng về; bỏ dấu đó (Properties > Unblock trên file zip) hoặc tự biên dịch như dưới đây thì không hỏi
nữa. Muốn hết hẳn cho mọi người dùng, kể cả Windows 11 bật Smart App Control, thì phải ký số file exe. Nếu bị nhận nhầm
là virus thì gửi file cho Microsoft xem lại tại <https://www.microsoft.com/wdsi/filesubmission>.

## Tự biên dịch

Không cần cài gì, Windows 10 đã có sẵn trình biên dịch.

1. Tải gói [bblanchon.PDFium.Win32](https://www.nuget.org/packages/bblanchon.PDFium.Win32/162.0.8230) (bấm “Download
   package”), đổi đuôi thành `.zip`, lấy `runtimes\win-x86\native\pdfium.dll` bỏ vào thư mục `lib`.
   SHA-256 của file này: `1B6527CD7A9D07BF50489369434AB2BC70B4A71A5A046A781256562700D1A5C3`
2. Chạy `build.cmd`. Kết quả nằm trong `dist`.

Có .NET SDK 8 thì dùng `dotnet build src -c Release` cũng được. Cách này ra đúng từng byte cùng một file, dù chạy trên
Windows hay Linux. Đóng gói thành file zip:

    python tools\package.py dist\SuaPDF.exe lib\pdfium.dll

Bước đóng gói bật thêm trong exe một cờ cho phép dùng tới 4 GB bộ nhớ. Muốn kiểm tra file phát hành có đúng là từ mã này
mà ra thì biên dịch bằng SDK, đóng gói rồi so `SuaPDF.exe` trong hai file zip.

## Mã nguồn

| Thư mục | Nội dung |
| --- | --- |
| `src/Core` | Đọc, ghi, giải mã PDF; font; gom ký tự thành dòng; sửa trang; hoàn tác. Không dính tới giao diện. |
| `src/Render` | Gọi PDFium để vẽ trang (PDFium chỉ vẽ, không đụng vào file). Đọc file ảnh, xoay màu ảnh. |
| `src/UI` | Cửa sổ, tab, khung gõ chữ, bảng bên phải. |
| `src/Data` | Bảng tên ký tự và bề rộng của 14 font chuẩn, do `tools/gen_fontdata.py` tạo. |
| `tests` | Chương trình kiểm tra lõi và các file mẫu. |
| `tests/windows` | Kịch bản chạy trên Windows: kiểm tra lõi, sửa file vừa in từ trình duyệt, máy in ảo và WordPad, điều khiển chuột và bàn phím thật, quét Defender. |

Mã viết theo C# 5 để trình biên dịch có sẵn trong Windows dịch được.

## Kiểm tra

`.github/workflows/sua-pdf.yml` chạy mỗi khi thư mục này thay đổi, trên Windows Server 2022 và 2025. Chạy riêng phần lõi:

    Tests.exe edit FILE.pdf       sửa từng dòng rồi so toàn bộ phần còn lại của trang
    Tests.exe rewrite FILE.pdf    ghi lại từng lệnh vẽ, trang phải y như cũ
    Tests.exe shapes FILE.pdf     xoá, dời, xoay, co giãn, đổi màu từng hình
    Tests.exe pictures FILE.pdf   thay và xoay màu từng ảnh rồi so từng điểm ảnh
    Tests.exe session FILE.pdf    xem trước, hoàn tác, làm lại, lưu, bấm chọn
    Tests.exe letters FILE.pdf    gõ vào mỗi dòng những chữ mà font trong file không có
    Tests.exe lines FILE.pdf DANH-SACH.txt    các dòng đọc được phải đúng như danh sách

## Giới hạn

- Đoạn văn trong PDF là nhiều dòng rời nên phải sửa từng dòng, chữ không tự tràn xuống dòng sau.
- Trang quét là ảnh: chương trình che chữ cũ rồi viết chữ mới lên trên. Chữ đã bị biến thành nét vẽ cũng phải làm vậy.
- Chưa hỗ trợ gõ chữ Ả Rập, Thái, Ấn Độ và các chữ cần ghép nét.

## Giấy phép của phần đi kèm

PDFium: [licenses/PDFium.txt](licenses/PDFium.txt). Bảng tên ký tự và số đo font của Adobe:
[licenses/Adobe.txt](licenses/Adobe.txt).
