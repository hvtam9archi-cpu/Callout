# Callout — AutoCAD Detail Extraction

Plugin AutoCAD viết bằng C# để trích chi tiết từ block và tạo Crop View cập nhật được từ mặt bằng 2D trong Model.

`CT` và `CT1` dùng `BlockReference` trực tiếp với XClip và một polyline viền riêng. `CROPVIEW` tạo block riêng, chỉ áp dụng XClip cho nhóm hình học bên trong.

## Yêu cầu

| Thành phần | Cấu hình hiện tại |
| --- | --- |
| Hệ điều hành | Windows x64 |
| Target framework | .NET Framework 4.8 (`net48`) |
| Ngôn ngữ / giao diện | C# 7.3 / WPF |
| CAD series trong manifest | `R24.0` đến `R24.3` |
| Host đã chạy kiểm thử | AutoCAD Core Console 2021 và 2023. Crop View đã thử trên 2023. |
| Reference API | Các package `AutoCAD.NET`, `AutoCAD.NET.Core`, `AutoCAD.NET.Model` phiên bản `23.1.0` |

Để build, cần .NET SDK/MSBuild hỗ trợ WPF và reference assemblies của .NET Framework 4.8. Các package Autodesk được restore qua NuGet; runtime DLL của AutoCAD không được đóng gói vào bundle.

## Các lệnh

| Lệnh | Chức năng |
| --- | --- |
| `CT` | Trích chi tiết, tạo polyline nối từ khung gốc đến khung chi tiết và hai đầu tròn liên kết. |
| `CT1` | Trích chi tiết có bubble tại nguồn và tiêu đề chi tiết. |
| `CT1LINK` | Gắn liên kết cho bộ CT1 có sẵn. Chọn bubble nguồn, polyline nối và chấm tròn theo thứ tự. |
| `CT1UNLINK` | Tháo liên kết hình học CT1. Chọn bubble nguồn, đường nối hoặc chấm tròn. |
| `CT2` | Chọn block khung bản vẽ và các attribute dùng cho số tờ, tỷ lệ. |
| `CTS` | Xem danh sách liên kết giữa block nguồn và chi tiết `CT1`, chọn mục để zoom đến đối tượng. |
| `CTFIXCROP` | Bổ sung tham chiếu cho spatial filter hiện có để hỗ trợ copy crop sang DWG khác. |
| `CROPVIEWSETUP` | Chọn các đối tượng mẫu để nhận diện layer, tên block và tag mã trục. Lưu bộ lọc trong DWG. |
| `CROPVIEW` | Chọn vùng chữ nhật, đặt tỷ lệ, xem trước và đặt view trong Model. |
| `CROPVIEWEDIT` | Chỉnh một view hoặc tạo bản sao độc lập. |
| `CROPVIEWREFRESH` | Quét lại vùng nguồn và cập nhật một hoặc nhiều view đã chọn. |

Ribbon **TH Tools → Detail Callout** cung cấp các nút CT, CT1, CTS, CT2, Crop View, Edit View, Refresh và Setup.

## Crop View trong Model

### Tạo view đầu tiên

1. Vào thẻ **Model**. Dùng mặt bằng 2D vẽ theo mm, các cạnh khung song song X/Y của WCS. Chạy `CROPVIEWSETUP` → `Samples` nếu bản vẽ dùng tên layer hoặc tên block riêng.
2. Lần lượt chọn mẫu nét tường, hatch tường, block cột, chữ, đường trục và block ký hiệu trục. Mỗi nhóm có thể chọn nhiều mẫu. Enter khi chưa chọn sẽ giữ danh sách hiện có. Dùng `Pattern` nếu muốn lọc thêm theo mẫu hatch trên các layer đã chọn. Tách layer trục khỏi nét tường và dùng hai tên block khác nhau cho cột và ký hiệu.
3. Nhập tag chứa mã trục. Dùng `*` nếu mỗi ký hiệu chỉ có một Attribute có nội dung. Khe mặc định từ mép crop đến vành là 3 mm trên giấy. Plugin lấy tâm và bán kính từ Circle lớn nhất hiện trong định nghĩa block. Nếu thiếu Circle, điểm chèn và đường kính dự phòng 8 mm giấy được dùng để tính vị trí.
4. Gọi `CROPVIEW`, chỉ hai góc đối diện trên nguồn, xác nhận mẫu số nguồn và đích. Nếu đã cấu hình `CT2`, tỷ lệ tại tâm vùng nguồn được đề xuất tự động. Chọn `Frame` ở bước nhập tỷ lệ đích rồi chỉ một điểm trong khung đích để đọc tỷ lệ từ khung đó. Mặc định khi nhập tay là 100 và 50.
5. Kiểm tra số lượng từng nhóm, mã trục và các cảnh báo trên dòng lệnh. Dùng `Filters` để sửa mẫu, `Grid` để chỉnh đầu trục, `Scale` để đổi tỷ lệ hoặc `Scope` để giới hạn mặt bằng tìm trục. Chọn `Place` hoặc Enter để kéo xem trước. Điểm đặt ứng với góc dưới trái khung. Esc hủy các thay đổi tạm.
6. Sau khi sửa mặt bằng, chạy `CROPVIEWREFRESH` và chọn các view cần làm mới. Mỗi view được dựng lại từ nguồn trước khi thay kết quả cũ. Nếu không tìm được đối tượng phù hợp hoặc dựng thất bại, view cũ được giữ lại.

### Sửa một view

| Tùy chọn của `CROPVIEWEDIT` | Thao tác |
| --- | --- |
| `Region`, `Scale` | Chỉ lại hai góc trên nguồn hoặc nhập lại tỷ lệ. Giữ vị trí đặt. |
| `Grid` | `All` đặt chế độ chung và xóa các chỉnh riêng. `Single` chọn một trục nguồn, có thể ghép lại bằng `Pick` và dời riêng từng đầu theo mm giấy. `Gap` chỉnh khe. `Reset` đưa cách đặt đầu về theo nguồn. |
| `Scope` | `Window` khoanh cả hai đầu đường trục và tâm ký hiệu của mặt bằng đang xét. `All` tìm trong toàn Model. |
| `Boundary` | Bật/tắt viền phụ trên layer không in `TH-CROPVIEW-NOPLOT`. Plugin giữ nguyên biến `XCLIPFRAME` của DWG. |
| `Hide`, `Show` | Chọn đối tượng **trên nguồn** để ẩn riêng trong view hoặc bỏ ẩn tất cả. |
| `Offset` | Chọn TEXT/MTEXT nguồn, nhập độ dời X và Y theo mm giấy. Nhập hai số 0 để về vị trí gốc. |
| `Filters` | Áp dụng bộ lọc hiện đã lưu bằng `CROPVIEWSETUP` cho view đang chọn. |
| `Duplicate`, `Refresh` | Tạo bản độc lập tại vị trí mới hoặc cập nhật view đang chọn. |

`Grid` hỗ trợ `Source` theo các đầu có nhãn gốc, `Start` hoặc `End` theo chiều vẽ, `Both` cho hai đầu và `None` để chỉ giữ đường tim. Nếu thiếu ký hiệu hoặc có mã mâu thuẫn, xem cảnh báo và dùng `Grid → Single → Pick` để chỉ lại block nguồn. Khi đã ghép bằng tay, chọn `Start`, `End` hoặc `Both` để quyết định vị trí.

### Tỷ lệ, liên kết và giới hạn

- Tường, hatch và block cột giữ kích thước thật. XClip chỉ giới hạn hiển thị. Hình học bên ngoài khung có thể vẫn còn trong block, cần lưu ý nếu đo bóc khối lượng. Nét tường nhận LINE, ARC, CIRCLE và LWPOLYLINE. Cột và ký hiệu dùng tên hiệu lực của block động.
- TEXT và MTEXT được lọc theo điểm neo, kể cả điểm trên biên. Hệ số đổi cỡ bằng mẫu số đích chia mẫu số nguồn. Chẳng hạn, từ 1:100 sang 1:50, tường 4.000 × 200 vẫn giữ nguyên, chữ 250 còn 125, đầu trục 800 còn 400 và tâm cách biên 350 khi trục vuông góc, khe 3 mm giấy. Cảnh báo chồng chữ dựa trên khung bao, có thể báo dư với chữ xiên. Kiểm tra riêng các bản sao tĩnh Annotative.
- Trục nhận LINE hoặc LWPOLYLINE thẳng hai đỉnh trên mặt phẳng XY. Đường trùng biên, chạm góc hoặc chỉ giao khi kéo dài được bỏ qua. Ghép theo tim, đầu mút và mã trước khi cắt. Chưa tự nối nhiều đoạn, xử lý trục cong, cắt đa giác, nguồn Xref hoặc bóc tách cả mặt bằng lồng trong block.
- Mỗi INSERT có Xrecord riêng, lưu định danh DWG, vùng nguồn cố định, bộ lọc, tỷ lệ, ghép đầu trục và chỉnh sửa theo handle. `MOVE` chỉ dời view. `COPY` có thể dùng chung định nghĩa ban đầu và sẽ tách khi cập nhật. Xóa view giữ nguyên nguồn. Nếu di chuyển cả mặt bằng gốc, dùng `Region` để chỉ lại vùng. Giữ hệ số chèn 1 và dùng `Scale` trong `CROPVIEWEDIT` để đổi tỷ lệ trình bày.
- Làm mới theo lệnh trong cùng DWG. Chỉnh trực tiếp nội dung block kết quả có thể bị ghi đè khi làm mới. Khối cột và ký hiệu vẫn dùng định nghĩa block gốc. Các nét trên layer tắt/đóng băng được bỏ qua khi quét.

## Sử dụng CT và CT1

1. Chạy `CT2` nếu cần tự lấy số tờ và dimscale từ block khung. Chọn block khung có attribute, chọn tag số tờ và tag tỷ lệ, rồi lưu thiết lập.
2. Chạy `CT` hoặc `CT1` và chọn một `BlockReference` nguồn.
3. Chọn đường bao khép kín: polyline, circle hoặc curve khép kín phù hợp.
4. Di chuyển chuột để đặt chi tiết. Trong lúc preview:
   - `↑`, `W` hoặc `+`: tăng tỷ lệ thêm 1.
   - `↓`, `S` hoặc `-`: giảm tỷ lệ bớt 1, tối thiểu 1.
   - `Esc`: hủy thao tác.
   - Preview di chuyển và phóng theo vùng trích vừa chọn, kể cả khi block nguồn đã có XClip khác.
5. Chọn vị trí đặt. Nếu không tìm được tỷ lệ từ block khung, nhập dimscale khi được hỏi.

Plugin tạo bản sao instance của block bằng `DeepCloneObjects`, gắn XClip, thêm polyline viền và dimension từ hình học trong vùng trích. `CT1` thêm bubble số chi tiết và số tờ; liên kết được lưu cùng DWG bằng Xrecord.

Chi tiết vẫn dùng chung định nghĩa block với nguồn. Chỉnh định nghĩa bằng `BEDIT` có thể ảnh hưởng cả nguồn và các chi tiết dùng định nghĩa đó.

Thiết lập `CT2` hiện được lưu trong bộ nhớ của phiên AutoCAD; khi khởi động phiên mới, cần chọn lại thiết lập. Liên kết `CT1` đã ghi vào DWG vẫn được giữ khi lưu/mở file.

### Dimension tự động

- Bỏ đường bao vùng trích, kể cả đường bao trùng hình học nằm trong block lồng. Không dùng mép khung hoặc giao điểm do XClip cắt ra làm chân dim.
- Chọn cạnh thẳng, cạnh polyline và tâm lỗ; bỏ chữ, hatch, dimension có sẵn và hình học trên layer tắt/đóng băng. Cạnh hoặc lỗ/cung bị khung cắt qua được bỏ khỏi dim tự động.
- Dùng dim tuyến tính cho cạnh ngang/dọc và khoảng cách tâm lỗ; chân đường dóng đặt tại điểm thật trên hình học. Dùng `DAL` cho chiều dài cạnh nghiêng, `DRA` cho bán kính cung (cả bulge), `DDI` cho đường kính circle/polyline tròn.
- Gộp các cung/lỗ cùng loại và cùng bán kính bằng một dim kèm số lượng; không gộp các bán kính chỉ vì dimscale lớn. Bỏ các cạnh và lỗ trùng hình học; giảm các mốc tuyến tính quá sát nhau để giữ khoảng đọc chữ.
- Giá trị đo bù tỷ lệ phóng chi tiết. Circle/arc bị scale không đều dùng kích thước tuyến tính từ cực trị thật của ellipse, không tạo dim bán kính/đường kính sai.

### Vị trí bubble nguồn CT1

Bubble được bố trí sau khi có dimension và tiêu đề. Plugin thử các vị trí xung quanh khung nguồn, tránh phạm vi hình học, chữ, attribute và bubble hiện có trong cùng không gian bản vẽ, gồm đối tượng trong block lồng. Phạm vi kiểm tra có khoảng hở và có thể bảo thủ đối với hình nghiêng hoặc hình cong. Nếu vùng xung quanh quá chật, bubble được đưa ra ngoài phạm vi đang có đối tượng.

Khi tạo, đường nối đặt một đầu trên khung nguồn và đầu còn lại trên vòng ngoài bubble. Sau khi `MOVE` bubble nguồn hoặc khi CT2 đổi tỷ lệ, đầu nối bám vào vòng ngoài theo hướng từ đỉnh áp chót, còn điểm neo và các đỉnh giữa giữ nguyên. Kéo riêng chấm tròn để đổi điểm neo hoặc kéo grip đầu đường nối để chấm đi theo. Nếu kéo cả đường nối và chấm trong cùng một lệnh, đường nối làm mốc. Chấm CT1 đã xóa vẫn giữ trạng thái xóa.

Có thể thêm, bớt hoặc kéo các đỉnh giữa bằng grip hoặc `PEDIT`. Watcher chỉ chỉnh các đầu của polyline đồng phẳng với bubble, sau khi lệnh kết thúc. Vị trí bubble do người dùng đặt được giữ nguyên; tìm chỗ trống tự động chỉ chạy khi tạo CT1. Đường nối có thể cắt qua hình học khác trên đường đi.

Với CT1 từ phiên bản cũ, chạy `CT1LINK` rồi chọn đúng bubble nguồn, đường nối hở và chấm tròn. Polyline phải theo hướng từ chấm đến bubble. Dùng `REVERSE` trước khi gắn nếu chiều ngược lại. Bubble liên kết cần có vòng tròn tâm trùng điểm chèn. Để tự do chỉnh cả đầu phía bubble, chạy `CT1UNLINK`. Lệnh giữ hình học và liên kết số tờ với tiêu đề, rồi cho phép dùng `CT1LINK` để gắn lại.

## Chuyển DWG sang máy không cài Callout

Hình học được lưu bằng đối tượng AutoCAD chuẩn: block, XClip (`SpatialFilter`), polyline, attribute, chữ và dimension. Metadata liên kết là Xrecord trong DWG; không có custom entity, proxy do Callout tạo hoặc field cần bộ xử lý của plugin. Máy nhận không cần `Callout.dll` để mở, sửa bằng lệnh AutoCAD, lưu lại và copy toàn bộ chi tiết.

Khi không nạp plugin, số tờ, đường nối và chấm tròn giữ hình học đã lưu và vẫn chỉnh được bằng lệnh AutoCAD. Đồng bộ số tờ, tỷ lệ và đường nối cần Callout. Các lệnh bổ sung nêu trên có khi cài plugin.

Khi copy sang DWG khác, chọn cả block chi tiết, viền, dimension và annotation. Chọn cả đường nối với hai chấm của CT, hoặc cả bubble nguồn, đường nối và chấm của CT1 để mang theo liên kết hình học. Copy riêng bubble CT1 tạo đối tượng độc lập với đường nối gốc.

Liên kết đầu tròn mới dùng soft pointer để các đối tượng được clone đúng vào không gian bản vẽ đích. Bản mới vẫn đọc hard pointer của liên kết cũ và chuyển đổi khi đồng bộ trên layer không khóa. Với DWG cũ, mở bằng bản plugin mới rồi lưu trước khi bàn giao; mở khóa layer đường nối nếu cần chuyển đổi liên kết. Xref, ảnh và font của bản vẽ nguồn vẫn cần được mang theo bằng quy trình bàn giao bản vẽ thông thường.

Bộ theo dõi quét liên kết đường nối và crop khi gắn vào bản vẽ, sau đó xử lý theo ID thay đổi. Khi CT2 đã cấu hình, watcher lập chỉ mục từ khung tên đến các bubble CT1 theo từng vai trò. Sửa ký hiệu hoặc tỷ lệ một khung chỉ xét các liên kết thuộc khung đó. Ký hiệu lấy từ khung đích, tỷ lệ mỗi bubble lấy từ khung chứa nó. Khi khung đổi vị trí hoặc kích thước, watcher xét lại điểm chèn quanh khung để cập nhật chỉ mục. Chỉ mục được lập lại khi đổi cấu hình, làm mới thủ công hoặc đóng trình chỉnh sửa định nghĩa block. Các thay đổi lặp lại trong cùng lệnh được gộp. Khi hàng đợi trống, Idle thoát ngay.

Watcher kiểm tra cả trạng thái xóa của đối tượng và chuỗi owner trước khi mở ID. Dictionary/Xrecord/filter có owner đã xóa được bỏ qua, tránh `eWasErased` khi `QSAVE` hoặc đồng bộ sau chỉnh sửa. Tham chiếu lỗi không chặn các đường nối/crop còn hợp lệ; metadata và XClip bị xóa chủ động không bị khôi phục. Với CT, chấm bị xóa riêng được tạo lại khi đồng bộ đường nối còn liên kết hợp lệ.

## Chỉnh polyline nối bằng tay

Đường nối của `CT` gồm một polyline và hai polyline tròn được liên kết với vertex đầu/cuối:

- Chọn đường nối, kéo grip hoặc sửa vertex bằng các công cụ AutoCAD thông thường.
- Khi hoàn tất thao tác, hai đầu tròn tự về đúng vertex đầu và cuối.
- Kéo riêng một chấm bằng `MOVE` để chỉnh đúng đầu tương ứng. Khi di chuyển cùng đường nối, đường nối làm mốc.
- Có thể thêm hoặc chỉnh vertex giữa; plugin giữ nguyên hình dạng đường bạn đã chỉnh.
- Copy đường nối tạo liên kết riêng cho bản copy, tránh di chuyển nhầm đầu tròn của bản gốc.
- Liên kết được lưu cùng DWG. Tính năng tự cập nhật đầu tròn cần plugin được nạp trong phiên AutoCAD đang chỉnh sửa.

Khi tạo mới, đường nối bám vào đường bao thật, ưu tiên ít góc gấp và tránh đi xuyên khung. Khi khung nguồn và khung chi tiết chồng lên hoặc chạm nhau, plugin không vẽ đường nối.

Các đường nối cũ chưa có metadata liên kết cần được tạo lại bằng bản plugin mới để hai đầu tròn tự bám vertex.

## Copy chi tiết sang DWG khác

Chi tiết mới có tham chiếu bền vững tới `ACAD_FILTER/SPATIAL` để giữ XClip qua các bước clone và lưu/mở DWG. Chọn thêm polyline viền, dimension và annotation nếu muốn mang theo toàn bộ phần trình bày.

Plugin áp đường bao bằng lệnh `XCLIP` gốc, gọi đồng bộ trong command context sau khi đóng transaction tạo bản sao. Cách này tránh tình trạng có `SpatialFilter` trong DWG nhưng AutoCAD không nhận đường bao do khởi tạo filter bằng API trước khi nó thuộc Database. Nếu áp clip hoặc tạo annotation thất bại, plugin dọn block chi tiết và đường viền vừa tạo. Một lần Undo hoàn tác toàn bộ chi tiết vừa trích; Redo khôi phục cả XClip.

Khi gắn vào bản vẽ, watcher kiểm tra một lần các crop có metadata do Callout tạo. Sau lệnh chỉnh sửa, watcher cập nhật tham chiếu của các block/filter vừa thay đổi. Trạng thái tắt, đảo clip và thao tác xóa XClip chủ động được giữ; plugin không dựng lại đường bao đã bị xóa. Schema Xrecord hiện có được giữ nguyên. Các crop cũ chưa có metadata vẫn cần `CTFIXCROP`.

Với chi tiết tạo bằng bản plugin cũ:

1. Mở file nguồn còn XClip.
2. Chạy `CTFIXCROP`.
3. Lưu DWG rồi copy sang file đích.

`CTFIXCROP` xử lý filter còn tồn tại; lệnh không khôi phục đường bao của XClip đã bị mất hoàn toàn. Trong trường hợp đó, cần copy lại từ file nguồn còn crop.

## Build và cài đặt

Chạy PowerShell tại thư mục gốc repository:

```powershell
dotnet restore .\Callout\Callout.csproj
dotnet build .\Callout\Callout.csproj -c Release -p:Platform=x64 -f net48 --no-restore "-p:AppData=$env:APPDATA"
```

**Build có auto-deploy:** target `DeployBundle` chạy sau mỗi lần build và chép bundle vào `%APPDATA%\Autodesk\ApplicationPlugins\Callout.bundle`. Hãy lưu bản vẽ và đóng AutoCAD trước khi build bản cập nhật để giải phóng khóa DLL.

DLL build nằm tại `Callout\bin\x64\Release\Callout.dll`. Bundle có cấu trúc:

```text
Callout.bundle/
├── PackageContents.xml
└── Contents/
    ├── Callout.dll
    └── Resource/
```

Mở lại AutoCAD để nạp bundle. Có thể dùng `NETLOAD` với `Contents\Callout.dll` để nạp thủ công; giữ thư mục `Resource` cạnh DLL để các icon hoạt động.

### Build kiểm tra vào thư mục tạm

Đổi giá trị `AppData` để target auto-deploy chép bundle vào thư mục staging thay vì cập nhật bản đang cài:

```powershell
$staging = Join-Path $env:TEMP 'Callout-Build'
dotnet build .\Callout\Callout.csproj -c Release -p:Platform=x64 -f net48 --no-restore "-p:AppData=$staging"
```

Bundle kiểm tra nằm trong `$staging\Autodesk\ApplicationPlugins\Callout.bundle`.

## Kiểm thử

### Hình học thuần

Cần PowerShell 7 (`pwsh`). Bộ kiểm thử biên dịch trực tiếp các lớp hình học, không cần nạp AutoCAD:

```powershell
pwsh -NoProfile -File .\tests\Test-CalloutClipPolygon.ps1
```

Bao gồm 26 kiểm tra polygon và 16 tình huống đường nối: khung lõm, tự cắt, giao điểm với đường bao, đầu nối trên biên, không xuyên khung và các vị trí bố trí khác nhau.

### AutoCAD Core Console

Build plugin trước, sau đó build assembly kiểm thử riêng:

```powershell
dotnet restore .\tests\AutoCAD\Callout.NativeTests.csproj
dotnet build .\tests\AutoCAD\Callout.NativeTests.csproj -c Release -p:Platform=x64 --no-restore
dotnet restore .\tests\Portability\Callout.PortabilityTests.csproj
dotnet build .\tests\Portability\Callout.PortabilityTests.csproj -c Release -p:Platform=x64 --no-restore
```

Chỉ định đường dẫn Core Console và template có trên máy. Ví dụ với thư mục cài AutoCAD 2021 mặc định:

```powershell
$cadRoot = Join-Path $env:ProgramFiles 'Autodesk\AutoCAD 2021'
$console = Join-Path $cadRoot 'accoreconsole.exe'
$template = Join-Path $cadRoot 'Sample\Sheet Sets\Architectural\IRD.dwt'
pwsh -NoProfile -File .\tests\Test-CropRoundTrip.ps1 -CoreConsolePath $console -TemplatePath $template
```

Script chạy Core Console ẩn với profile riêng, mở template ở chế độ chỉ đọc và tạo DWG kiểm thử trong `%TEMP%`. Đường dẫn log được in khi chạy. Các lệnh kiểm thử chỉ thuộc assembly `Callout.NativeTests`, không được đóng gói vào plugin production.

Sau khi build Release và `Callout.NativeTests`, kiểm thử riêng Crop View trên AutoCAD 2023 bằng lệnh sau.

```powershell
pwsh -NoProfile -File .\tests\Test-CropView.ps1 -Plot
```

Script tạo mặt bằng thử với tường xuyên khung, hatch liên kết có lỗ, cột ngoài biên, chữ xoay, MTEXT và tám trục. Các kiểm tra bao gồm chọn mẫu, xem trước qua lệnh, Undo/Redo, đổi biên, đổi tỷ lệ nhiều lần, COPY, sửa nguồn, ghép trục mâu thuẫn, lưu và mở lại. Nếu có thư viện mẫu AutoCAD, script còn thử block động trong `Architectural - Metric.dwg`. Tùy chọn `-Plot` xuất `plot.pdf` để đối chiếu trực quan trong thư mục log.

Các ca kiểm thử native bao gồm:

- Giữ spatial filter sau khi lưu/mở DWG và clone qua hai database.
- Block dịch chuyển, quay/phóng tỷ lệ, mirror và crop cũ được sửa.
- Native `XCLIP` nhận đường bao ngay trong phiên tạo/sửa; thay đường bao đang có, clipdepth kế thừa, xóa clip chủ động và Undo/Redo.
- Khung trích có Z khác 0; xác nhận cả hai cờ depth clipping đều tắt trong DXF.
- Chạy trọn CT/CT1 bằng đầu vào kịch bản, kiểm tra crop trong hệ tọa độ block, một bước Undo/Redo và WBLOCK toàn bộ chi tiết tạo ra.
- Loại khung/annotation/layer ẩn khỏi dim, kiểm tra entity native DRA/DDI/DAL, chân dim trên hình học, bán kính gần nhau, tỷ lệ/mirror, bulge, ellipse quay/scale không đều và đối tượng bị cắt.
- Đặt tám bubble liên tiếp với vật cản lồng trong block và số tờ trống/có chữ; kiểm tra khoảng cách, attribute, cao độ và hai đầu đường nối. File `annotation-bubble-layout.dwg` được lưu trong thư mục kết quả kiểm thử.
- Sửa vertex đầu/cuối, thêm vertex giữa và cập nhật hai đầu tròn.
- Chỉnh bubble và điểm neo CT1, giữ đỉnh giữa, bám vòng ngoài sau khi CT2 đổi tỷ lệ, chạy `CT1UNLINK` / `CT1LINK`, kiểm tra COPY, WBLOCK, lưu/mở và Undo/Redo. COPY riêng một chấm hoặc bubble không tác động lên bản gốc.
- Đồng bộ khi block/owner, dictionary, Xrecord hoặc đầu tròn đã xóa; kiểm tra đối tượng con bị xóa theo owner, không phục hồi crop đã xóa và vẫn cập nhật các liên kết còn tốt.
- `SAVEAS` và ba lần `QSAVE` thật trên DWG tạm có dictionary đường nối đã xóa; kiểm tra không còn báo `eWasErased`, liên kết tốt vẫn cập nhật và dữ liệu đã xóa không được phục hồi.
- Với 25.000 block và 25.000 polyline thường, sửa khung CT2 vẫn cập nhật số tờ và tỷ lệ CT1, Undo/Redo và QSAVE giữ đúng kết quả. Sửa block và attribute thường trùng tên tag không kích hoạt cập nhật bubble.
- Với 256 khung, 8.192 cặp CT1 và 50.000 đối tượng thường, đo 9 lần sửa ký hiệu và tỷ lệ một khung sau khi lập chỉ mục. Ca kiểm thử xác nhận chỉ 64 cặp liên quan được cập nhật đúng vai trò, bổ sung kiểm tra chuyển bubble, khung chồng nhau và Undo/Redo.
- Kiểm tra CT giữ `DIMBLK` của bản vẽ và lệnh `CTFIXCROP` chạy được trên fixture XClip.
- Copy riêng đường nối, copy cả bộ đối tượng và WBLOCK sang database khác.
- Lưu/mở liên kết đầu tròn, callback cập nhật sau lệnh và Undo/Redo.
- Chuyển liên kết đầu tròn cũ từ hard pointer sang soft pointer.
- Xử lý theo ID trên bản vẽ có 10.000 polyline thường; không đồng bộ đường nối không nằm trong tập thay đổi.
- Mở DWG trong tiến trình Core Console riêng, chỉ nạp assembly kiểm thử không tham chiếu Callout và xác nhận `Callout.dll` không được nạp. Kiểm tra REGEN, hình học native, XClip, attribute, dimension, sửa bằng API AutoCAD, lưu/mở lại và WBLOCK toàn bộ chi tiết, bao gồm cả hai đầu tròn và tham chiếu ngược.

Các ca mới về XClip, lệnh CT/CT1, Undo/Redo và phiên không nạp Callout được xác minh trên AutoCAD Core Console 2021. Bộ kiểm thử trước đó cũng đã chạy trên AutoCAD 2023. Preview khi kéo chuột, thao tác grip trực tiếp, in ấn, các phiên bản host khác và block dynamic/annotative thực tế cần được kiểm tra trong giao diện AutoCAD với dữ liệu sử dụng.

## Cấu trúc mã nguồn

| File | Vai trò |
| --- | --- |
| `CalloutCommand.cs` | Đăng ký các lệnh AutoCAD. |
| `CropViews/` | Lệnh, bộ lọc, Xrecord, ghép trục, dựng hình, xem trước và cập nhật Crop View. |
| `CalloutCoreLogic.cs` | Điều phối trích chi tiết, transaction, XClip và dimension. |
| `CalloutDimensionService.cs` | Chọn đặc trưng hình học và tạo dimension native theo loại. |
| `CalloutBubblePlacement.cs` | Tìm vị trí bubble nguồn CT1 và tạo đường nối đúng hai đầu. |
| `CalloutBubbleLeaderLinks.cs` | Lưu quan hệ bubble, đường nối và chấm CT1 và đồng bộ các đầu nối sau chỉnh sửa. |
| `CalloutJig.cs` | Preview bằng `DrawJig`/`PushClipBoundary` và xử lý phím tỷ lệ. |
| `CalloutClipPolygon.cs` | Validation polygon, kiểm tra điểm và giao cắt hình học thuần. |
| `CalloutLeaderRouter.cs` | Chọn đường nối vuông góc giữa hai đường bao. |
| `CalloutGeometryService.cs` | Tạo polyline nối và hai đầu tròn trong bộ nhớ. |
| `CalloutLeaderLinks.cs` | Lưu liên kết và đồng bộ đầu tròn theo vertex. |
| `CalloutCropStorage.cs` | Lưu tham chiếu bền vững tới spatial filter. |
| `CalloutMappingRepository.cs` | Lưu/đọc liên kết bubble `CT1` trong DWG. |
| `CalloutObjectAccess.cs` | Kiểm tra ID/owner còn sống và đọc an toàn tham chiếu watcher. |
| `CalloutServices.cs` | Cấu hình phiên làm việc và watcher cập nhật đối tượng. |
| `CalloutHelpers.cs` | Helper block, attribute, layer, style và title block. |
| `RibbonSetup.cs` | Lifecycle plugin và Ribbon. |
| `tests/` | Kiểm thử hình học và kiểm thử native trong Core Console. |

## Giới hạn hiện tại

- Khung trích phải khép kín và nằm trên mặt phẳng song song XY trong WCS và hệ tọa độ block.
- Circle và các đoạn cong được xấp xỉ bằng polygon khi tạo clip; đỉnh góc của polyline được giữ lại.
- Circle/arc sau scale không đều được xử lý cho dim tuyến tính; plugin bỏ dim bán kính/đường kính khi hình đã trở thành dạng ellipse.
- Liên kết `CT1` và đầu tròn chỉ được tự nhận diện khi đã có metadata của bản plugin mới; dữ liệu cũ không được ghép cặp bằng suy đoán vị trí.

Repository: [hvtam9archi-cpu/Callout](https://github.com/hvtam9archi-cpu/Callout).
