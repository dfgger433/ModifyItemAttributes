# 物品与配方 · Modify Item Attributes 1.3.0

适用环境：Casualties Unknown、BepInEx 5、[CUCoreLib](https://github.com/jimmyking9999999/CUCoreLib) 1.2.1。将 `ModifyItemAttributes.dll` 放入 `BepInEx/plugins/ModifyItemAttributes/`，完全退出并重新启动游戏。

## 第一次使用

配置固定在实际加载的 `ModifyItemAttributes.dll` 旁边。进入世界后，先取得 CCL 和可选的 LibRecipeConfig 初始化后的游戏物品与配方，再检查单项文件，存在则读取应用，缺失则生成。新安装需进入世界一次；运行中追加的物品、配方也会定期检查。1.2 不再从 `BepInEx/config` 加载配置。

从 1.2.0 升级时，如果英文目录不存在，插件会把 DLL 旁的 `属性` 和 `配方` 分别重命名为 `Attributes` 和 `Recipes`，保留原来的 Mod 名、物品名和文件内容。若中英文目录已经同时存在，插件只使用英文目录并写入警告，不覆盖同名文件。

- `BepInEx/plugins/ModifyItemAttributes/Attributes/<Mod 名>/<物品名>.json`：每个文件直接存一件物品的属性。同名时用 ID 区分。
- `BepInEx/plugins/ModifyItemAttributes/Recipes/<Mod 名>/<产物名>.json`：同一来源和产物的多种做法放在一起，按产物 ID 加原配方指纹区分。同配方重排不影响匹配。原 Mod 更新配方内容后会产生新键，请对照后迁移修改。
- 无 CCL 来源的数据放在 `原版` 文件夹，缺少名称时使用 ID。每个属性文件在 `Recipes` 下都有同名文件，保留相同的 Mod 子目录。

没有本来源制作配方时，文件中用 `$item` 标记占位，含 `id`、`name`、`mod`、`modId`、`placeholder: true`、`recipe: null` 和 `note`。可以修改 `note` 写备注，保存后会热重载。工作台中可搜索「暂无配方」，占位条目不会加入游戏制作列表。若其他 Mod 提供真实配方，编辑器显示真实配方而不重复展示占位条目。液体配方与同名的物品占位可以共存。将来注册了对应的物品配方，插件会自动补入并移除该占位标记。

`mod` 优先显示 CCL 所记录的所有者在 BepInEx 中的名称，查不到名称时使用所有者 GUID；CCL 没有记录所有者时，直接显示物品或产物 ID。`modId` 为所有者 GUID，没有时为 `null`。不要修改外层键、物品 `id`、来源或显示名称。

## 游戏教程 → 物品教程

在原生教程选课页选择「物品教程」，按名称或 ID 搜索。原生课程直接引用的物品和已有对应教程词条的物品会跳过；其余按物品 ID 自动补录，重复扫描不会重复添加。页面使用游戏物品说明、当前重量、穿戴条件、腐坏时间及可用配方。运行时生成，不写入原版语言文件，不更改通关记录。此功能不需要打开调试开关，进入课程仍遵循游戏本身的角色限制。

## 从背包编辑配方

进入「设置 → 物品与配方」，打开默认关闭的「调试：背包配方编辑器」。进入世界后打开普通背包，点右上角「配置配方」。按名称、产物 ID、材料 ID、特性或来源搜索。选择一条配方，在右侧修改，点「保存并应用」。保存成功时显示「已保存并应用」，滚动和搜索不会把状态改回未保存。按 Esc 可关闭编辑器。

在游戏运行期间修改已有分项 JSON，插件会自动检测并应用，也可以点工作台右上方「热重载」立即重读全部属性和配方。自动检测无需开启调试。遇到外部修改冲突，先记下草稿内容，再点「撤销编辑」读取最新生效值。手动更改物品和配方后无需重启游戏，首次升级 DLL 需重启一次。

- 数量是正整数；普通物品状态和材料用量按 0–1 填写，例如 0.5 表示 50%。液体用量按 mL 填写。要使用两件相同材料，添加两行。
- 点击「物品 ID」可切换到「特性 ID」，再填写特性值。`itemId` 和 `qualityId` 二选一。使用游戏内部 ID，不要填写翻译名。分类可填 Materials、Tools、Medicine、Utilities、Food 或保留原配方的扩展分类。
- 「撤销编辑」重新读取当前生效的配方。「载入初始配方」取本次进世界时、本插件应用修改之前的配方，仍要点保存才生效。
- 手改配方产物 ID 时请同步检查材料中的 `ignoredId`：普通配方通常排除自己的产物，维修配方通常为 `null`。

## 编辑物品属性

用 UTF-8 文本编辑器修改已有条目并保存。`null` 表示该属性没有值或不覆盖；数字 `0` 与 `false` 会保留。例：对已有背包把 `capacity` 改成 60、`maxWeightPerItem` 改成 12、`encumbranceReductionPercent` 改成 75，表示可装总重 60、单件最多 12、内容物仅计入 25% 负重。

| 字段 | 用途 |
| --- | --- |
| `weight`、`scaleWeightWithCondition` | 基础重量、是否随状态变化 |
| `decayMinutes`、`rotSpeed` | 腐坏分钟数，修改分钟会同步实际腐坏速度；设为 0 可关闭。特殊物品可直接调整速度。潮湿、世界倍率等仍按游戏规则计算 |
| `wearable`、`wearSlotId`、`desiredWearLimb` | 可穿戴、槽位、身体部位。参照同类装备的有效组合，不会新增穿戴贴图或组件 |
| `insulation`、`armor`、`hitDurabilityLossMultiplier` | 保温、护甲、受击耐久损耗倍率 |
| `capacity`、`maxWeightPerItem`、`encumbranceReductionPercent` | 已有容器的总重上限、单件上限、减重百分比（0–100） |
| `liquidCapacity` | 已有液体容器的液体容量，与背包容量独立 |
| `value`、`untradeable`、`combineable` | 价值、禁止交易、可合并 |

如果其他 Mod 或游戏逻辑在运行时动态改写同一数值（如电池驱动的容器），以最后写入的值为准。

## Casualties Together 联机

适配本机 [Casualties Together](https://github.com/creaturefeaturelarry/casualties-together) 5.5.11 与 CCL 1.2.1。房主和加入者均需安装相同版本的本插件，并保持物品、配方 Mod 及其加载顺序一致。单机不要求安装 Together。

- 单机、房主和专用服务端加载本地 JSON。加入者通过 CCL 可靠消息取得房主生效值，入房和后加入均请求当前快照。配置只在内存中生效，客户端不应用自己的配置、不写入房主配置，联机中隐藏编辑入口；离开房间后恢复本地值。
- 房主保存、热重载或新增内容会通知客户端更新。客户端每 8 秒复核一次版本，漏收通知会重新获取。占位元数据和本地备注不参与联机制作。
- 未连接、未收到快照、协议或物品组件不匹配、配方定义或顺序不匹配时，安装本插件的客户端会提示并暂停制作。请核对双方版本、依赖、Mod 和加载顺序。插件不能强制未安装它的玩家同步，也不会自动安装缺失的 Mod。
- 联机验收：两端使用不同的本地重量和产量，加入后核对房主值并实际制作；在房主侧保存后重新检查，再让新玩家加入；断开后确认本地 JSON 未被覆盖。离线测试会模拟该消息流程，但不能替代真实双机联调。

## 恢复与验证

编辑器更新已有 JSON 会保留上一版 `.bak`。遇到加载错误时检查 BepInEx 日志，修复文件后再热重载。退出游戏后移走插件 DLL 即可停用。

在本项目目录运行 `dotnet build -c Release` 生成插件；`dotnet run --project tests/Smoke.csproj -c Release` 使用 .NET 10 和本机游戏程序集执行离线测试。测试数据只写到测试输出目录，不碰游戏配置和存档。
