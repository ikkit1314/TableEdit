# TableEdit (macOS)

一个独立编写的 CSV / TSV 表格编辑器（Avalonia + .NET 8），功能参考 Ron's Data Edit，但不包含其任何代码或资源。

对照目标已确定为新版 **Ron’s Data Edit**，目前尚未达到 1:1。已有功能、确认的限制和待对照项目见 [操作对照与验收清单](docs/RONS_PARITY.md)。

Rust 重写建议、当前功能缺口及分阶段验收见 [Rust migration plan](docs/RUST_MIGRATION.md)。

## 功能
- 打开：自动识别分隔符（`,` Tab `;` `|`）、编码（UTF-8/BOM、UTF-16、Latin-1）、引号内换行；拖放文件、Finder“打开方式”
- 编辑单元格、插入/复制/删除行、从剪贴板粘贴行、插入/重命名/删除/移动列、首行作为表头开关
- 点击列头切换升序 / 降序；Column 菜单可以恢复原始顺序。数字、日期、文本分开比较（"Item 2" 排在 "Item 10" 前，`1,5` 这类欧式小数也认），空值永远排在最后；30 万行约 0.2–0.6 秒
- 搜索（⌘F）：输入即筛选；多个词用空格分开（"全部词"或"任一词"都可以选）；`"短语"` 按整句匹配；`*` 和 `?` 是通配符；"Not" 用来取反；默认忽略大小写和重音（cafe 能找到 Café）；可以只搜某一列；匹配的格子会高亮，Enter / ⌘G 跳到下一个，⇧⌘G 跳到上一个
- 自动填充列（Column › Auto-Fill Column…，⇧⌘F）：按模板生成数据，可以填到现有列，也可以新建一列，还能顺便在末尾加 N 行。可选择填全部行、只填空格、只填选中行，或只填搜索结果里的行；可以撤销
  - `%n7%` 7 位数字，`%c7%` / `%C7%` 7 个小写 / 大写字母，`%a7%` / `%A7%` 字母数字混合（数字可以写任意长度）
  - `%n18-65%` 指定范围内的整数，`%row%` 行号，`%row:1000%` 从 1000 开始编号，`%pick:A|B|C%` 从中随机选一个
  - `%fname%` `%lname%` `%name%` `%email%` `%phone%` `%city%` `%country%` `%company%` `%date%` `%uuid%` `%bool%`（同一行里的名字和邮箱对得上）
  - `%[列名]%` 引用同一行另一列的值，`%%` 表示一个 % 号；例如 `(%n3%) %n3%-%n4%`、`%[First Name]%.%[Last Name]%@example.com`
- 打开文件时自动识别分隔符（`,` `;` Tab `|` `:`，也支持 Excel 写入的 `sep=` 行），并自动判断有没有表头；没有表头会自动补上 Column 1、Column 2…，状态栏会显示识别结果。识别错了可以用 File › Reopen with Delimiter 和 Column › First Row Is Header 改
- 行数没有硬性上限，只受内存限制：30 万行×10 列大约占 500 MB
- 查找与替换（整格匹配、正则、仅当前列、计数）
- 数据清理：去空白、删空行、去重、向下填充、大小写转换
- 列统计：空值、唯一值、求和/平均/中位数/标准差/最值、高频值
- 导出（当前筛选结果）：JSON、HTML、XML、Markdown、SQL INSERT、TSV、CSV
- 撤销/重做（⌘Z / ⇧⌘Z），未保存时关闭会提示

## 在 Windows 上打包 macOS 版
```
python packaging/package_macos.py
```
输出 `dist/TableEdit-macos-arm64.zip`（Apple 芯片）和 `dist/TableEdit-macos-x64.zip`（Intel）。

## 在 Mac 上安装（1.3.3 起）
从 Releases 下载对应芯片的 **DMG**，打开后把 **TableEdit.app** 拖到 **Applications**，推出磁盘映像，再从 Applications 启动。应用在 macOS 构建机上提前签名，不再要求下载后运行终端补签名。

DMG 本身不能代替 Apple Developer 签名和公证。若该 Release 标注 **Ad-hoc signed; not Apple-notarized**，首次启动可能仍需到 **系统设置 › 隐私与安全性 › 仍要打开** 批准 TableEdit（macOS 12 在“系统偏好设置 › 安全性与隐私”）。后续同一份已安装应用通常无需重复批准，新下载的更新可能需要再次批准。

完整签名、公证配置和本地打包步骤见 [macOS 发布说明](packaging/MACOS_RELEASE.md)。

## 在 Mac 上直接编译
安装 .NET 8 SDK 后运行 `packaging/build-on-mac.sh`。

## 单元格选择、删除与重复检查（1.3.0）

- 单击选中一个单元格；按住鼠标拖动可框选连续的矩形区域。拖到表格边缘会自动滚动。
- 先单击起点，再按住 **Shift** 点击终点，选中两点之间的单元格；继续 Shift 点击会保留原起点。
- **Shift+方向键** 扩展选区；**Ctrl+Shift+↑/↓** 扩展到当前列的首行 / 末行。macOS 同时支持 Cmd。
- **Ctrl+Space** 或 **Select Column** 选中当前列的可见单元格；点击左侧行号或 **Select Rows** 选中整行，Shift 点击行号选择连续多行。
- **整组移动行**：点击第一个行号，再按住 Shift 点击最后一个行号。拖动任一选中的绿色行号即可移动整组，保留原来顺序。也可以按 Shift+Space 选行，再用 Shift+↑/↓ 扩展选区。
- 拖到目标行上半部插到它前面，下半部插到它后面。绿线显示插入位置，标签显示移动前后的行号。例如，把第 2–4 行拖到第 8 行下方，标签会显示 **Rows 2–4 → Rows 6–8**。靠近表格上、下边缘可以自动滚动。
- 按 **Esc** 取消拖动，或用 **Alt/Option+↑/↓** 微调整组行的位置。移动后仍选中原记录；**Ctrl/Cmd+Z** 一次撤销。筛选时行号按可见结果计算，隐藏行保留在文件中的原位置。
- 点击列标题切换 **A→Z / Z→A** 排序；选择整列请使用 Select Column 或 Ctrl+Space。
- **Insert Row Above / Insert Row Below** 在当前行上方或下方插入空行，Row 菜单和单元格右键菜单都能用（**Enter** 为向下方插入）；可撤销。
- **Delete / Backspace** 清空选中单元格；**Delete Rows**、右键菜单或 **Ctrl/Cmd+Delete/Backspace** 删除这些单元格所在的整行。以上操作都支持撤销。
- **Ctrl/Cmd+C / X / V** 复制、剪切、粘贴矩形单元格，使用制表符分隔列。单个值可以填满选区；粘贴内容超出表格时会自动在末尾补行、在右边补列（一次撤销即可还原）。
- 双击、**F2 / Enter** 开始编辑单元格，也可以直接输入新值。编辑状态下保留文本框的选择和快捷键操作。
- **Find Column Duplicates** 检查当前列在整个文档中的重复值，显示每组的所有记录，包含首次出现的记录。比较区分大小写和空格，忽略空单元格；不会删除数据。删除 / 修改重复项后结果会刷新，**Show All** 清除筛选。
- 去重两种方式（Data 菜单，都支持撤销）：**Remove Duplicate Rows** 删除所有单元格完全相同的整行，保留首次出现；**Remove Rows Duplicated in Current Column** 按当前列的值去重，只保留每个值首次出现的那一行，忽略空单元格。

### Interaction checks

See [tests/README.md](tests/README.md) for native mouse/keyboard regression checks. These cover cell selection, drag/Shift ranges, deletion/undo, sorting, duplicate filtering, editing and edge scrolling.

## 选区内批量操作（1.3.1）

- **Find & Replace** 的 **Scope** 可选 **Visible cells**（可见单元格）、**Current column**（当前可见列）或 **Selected cells**（选中单元格）。
- 选择 **Selected cells** 时记录当前选区；连续查找、计数和替换都保留该范围。要换范围，在表格中重新选择后点击 **Use current selection**。
- 排序后仍追踪原来的记录；筛选隐藏的行不参与操作。切换文件或重建列后会要求重新选择，避免沿用旧范围。
- **Data › Selected Cells** 可对选区去空白、转换大小写或标题大小写；右键菜单也提供去空白和大小写转换。
- 批量替换与转换可以一次撤销/重做；清空或修改单元格后，当前搜索及重复筛选会刷新。

## 输入覆盖与重复值高亮（1.3.3）

- 选中一个或多个单元格后直接输入新内容，按 Enter 提交时会覆盖全部选中的格子；不会附加到旧内容后面。Esc 取消输入，一次撤销恢复所有格子各自原来的值。
- 选中整列后直接输入也会覆盖该列全部可见单元格。F2、Enter 或双击进入的普通编辑仍只处理当前格子。
- 列重复结果会把重复格子标黄；选中的重复格子使用紫色，未选列不变色。Show All 同时清除重复筛选和高亮。
- 修复清空搜索框后的延迟刷新清除刚建立的单元格选区的问题。

## 同时打开多个 CSV（1.3.4）

- **File › Open…（⌘O）** 可以同时选择多个文件，每个 CSV 使用独立窗口；Finder 的“打开方式”、拖入多个文件和命令行多文件参数也使用同样的规则。
- **File › New Window（⌘N）** 新建空白窗口；使用 **Window** 菜单切换已经打开的 CSV，也可恢复最小化的窗口。
- 文件开始加载时立即占用它的目标窗口，修复多文件一起到达时互相覆盖、最终只显示一个 CSV 的问题。
- 已经打开或正在加载的同一文件会聚焦原窗口，不会重新读取并覆盖未保存的编辑；有未保存内容的空白窗口也不会被新文件替换。
- 关闭一个窗口不会关闭其他 CSV；每个窗口拥有独立的数据、保存路径及撤销记录。

## 粘贴自动扩表与随机资料填充

- **⌘V 粘贴超出表格**：粘贴的行数或列数比表格多时，会自动在末尾添加行、在右边添加列（Column 4、Column 5…），不再提示“Paste exceeds the table”。从表格软件复制时末尾的空行会被忽略。粘贴后自动选中粘贴的区域；一次 ⌘Z 同时撤销新加的行列和写入的值。空表格（没有行）也可以直接粘贴。
- **Data › Fill Profiles with Random Data…（⇧⌘P）**：按列名自动识别资料字段，每行生成一个随机的人，并填进对应的列。
  - 识别 `PROFILE_NAME;EMAIL;PHONE;SHIPPING_FIRST_NAME;…;BILLING_SAME_AS_SHIPPING;CARD_HOLDER_NAME;CARD_TYPE;CARD_NUMBER;CARD_MONTH;CARD_YEAR;CARD_CVV;ONE_CHECKOUT_PER_PROFILE` 这类表头，也识别 `First Name`、`Last Name`、`Address`、`Postal Code`、`Province` 等常见写法（不分大小写、空格、下划线）。
  - 默认只填空格：已经粘贴进去的邮箱会保留，PROFILE_NAME 默认用这一行的邮箱；已有的名字也会用到卡主姓名里。
  - 城市、州/省、ZIP/邮编、电话区号互相对应；可选美国或加拿大地址，可选写缩写（US、NY）或全称。
  - 勾选 Billing same as shipping 时账单地址和收货地址相同，BILLING_SAME_AS_SHIPPING 写 TRUE；ONE_CHECKOUT_PER_PROFILE 写 FALSE。
  - 卡号使用公开的测试卡号（4242…、5555… 等），不是真实卡，使用前请换成自己的卡。
  - 可以只填选中行或搜索结果中的行，也可以在末尾新增 N 个资料；表格里还没有这些列时可以一键添加标准列。整个操作一次撤销。

## 检查更新（1.4.0）

- **File › Check for Updates…**：读取 GitHub 上最新的 Release，和本机版本比较。有新版本时显示更新说明。
- 在 Mac 上点 **Download and Install**：自动下载对应芯片（Apple 芯片 / Intel）的 DMG，用 Release 里的 SHA256SUMS.txt 校验，把新版复制到 TableEdit 所在的文件夹旁边；点 **Install and Relaunch** 后 TableEdit 退出、替换成新版并重新打开。有未保存的文档时不会退出，会先提示保存。
- 安装好的 App 每天启动时会悄悄检查一次，只有发现新版本才弹出提示；可以在更新窗口关闭自动检查，或跳过某个版本。设置保存在 `~/Library/Application Support/TableEdit/update.json`。
- 如果 App 不在可写的文件夹里（比如直接从 DMG 运行），按钮会变成 **Download**，用浏览器下载 DMG 手动安装。Windows / Linux 只打开 Release 页面。
- 1.3.4 及更早的版本没有这个功能，需要手动安装一次 1.4.0，之后就可以在 App 内更新。

## 多列自动填充与重复粘贴（1.5.0）

- **Column › Auto-Fill Columns…（⇧⌘F）** 列出所有列，并按列名自动匹配模板：`SHIPPING_FIRST_NAME` → `%fname%`、`SHIPPING_ZIP` / `Postal Code` → `%zip%`、`CARD_CVV` → `%cvv%` 等。模板可以直接改，也可以用 Preset 替换当前选中的模板。
- 可以一次勾选多列（打开时默认勾选选中的列；**Tick All Matched** 勾选所有识别出来的列），一步填完。同一行的所有列属于同一个随机的人：卡主姓名和名字一致，城市、州、ZIP、电话区号互相对应。可勾选加拿大地址。
- 新增模板：`%street%` `%apt%` `%state%` `%statename%` `%zip%` `%countrycode%` `%phone10%` `%cardtype%` `%cardnumber%` `%cardmonth%` `%cardyear%` `%cardyear4%` `%cvv%`；`%city%`、`%country%` 现在和地址其余部分对应。卡号是公开的测试卡号。
- **重复粘贴**：复制一行，选中多行再粘贴，这一行会重复填进每个选中的行（宽度按复制的行向右展开）；复制多行时也会按顺序循环填满选区。一次撤销即可还原。

## Windows updates (1.5.3)

Windows now supports **File > Check for Updates > Download and Install > Install and Relaunch**, along with automatic update checks. Save all edited documents and close other TableEdit processes first. The portable app folder and its parent must be writable. Updates verify SHA-256 and the package version, preserve files beside the app, and retain a sibling `*.previous-*` folder for recovery.

Windows 1.5.2 and earlier need one manual ZIP download to install 1.5.3. Future updates can then install through the app.

## Rename columns (1.5.4)

Double-click a column heading to rename it. Enter confirms, Escape cancels, and Ctrl/Cmd+Z undoes the rename. Single-click a heading to sort.

## Quick additions (1.5.5)

Click the empty header space to the right of the last column to add a column. Press Enter on the last visible row to add a blank row and move to its first cell, committing an active edit first. Use F2 or double-click to edit a cell in the last row. Both additions support Undo.
