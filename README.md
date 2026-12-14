# P900 数传配置

Windows 桌面工具，用于读取、查看和编辑 Microhard P900 参数。

## 使用

1. 打开 P900.exe，选择串口和电脑与电台之间的连接速率。软件枚举 Windows 当前串口，并显示可用的设备名、厂商、硬件编号和位置。默认 230400 bps。已经通过 CFG 上电时，选择对应模式，手册默认 9600 bps。
2. 点击「读取电台」。正常透传模式下会短暂停止透传，读取后由电台应答恢复。CFG 模式保持原样。
3. 常用参数可直接编辑。点「全部参数」按编号、名称或分类查找。草稿列使用参数编码。电台未返回的项目和状态量可以通过筛选查看。
4. 点击「预览变更」核对后写入。离线样例和打开的配置可编辑草稿并导出。「原始回包」保留电台应答。「导出配置」保存快照和草稿，写入前也会备份到 Windows 本地应用数据目录下的 P900\Backups。

程序优先用 AT&V1 读取扩展寄存器，在老固件拒绝该命令时回退到 AT&V。有手册写入定义且由电台回传的项目可编辑。RSSI、驻波比、出厂地区码和缺写入定义的固件专有值供查看。

修改串口速率、数据格式、电气接口、流控等会影响配置入口的项目时，使用 CFG 模式读写。设备回执和独立重读一致用于判断软件保存结果。掉电保持和对端实际收发需单独验证。

## 构建

发布版为 Windows x64 独立程序，内置 .NET 运行时。源代码构建需要 .NET 10 SDK。

```powershell
dotnet build .\P900.App.csproj -c Release
dotnet run --project .\tests\Verify.csproj -c Release
dotnet publish .\P900.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o .\artifacts\portable
```

串口格式和寄存器释义依据《Pico Series P900 Operating Manual》v1.8。样例来自 P900 v1.48 的实际读取。写入流程与异常路径使用模拟串口验证。
