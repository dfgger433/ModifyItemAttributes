# 物品与配方 · Modify Item Attributes 1.0.0

适用环境：Casualties Unknown、BepInEx 5、[CUCoreLib](https://github.com/jimmyking9999999/CUCoreLib) 1.2.1。将 `ModifyItemAttributes.dll` 放入 `BepInEx/plugins/ModifyItemAttributes/`，完全退出并重新启动游戏。

## 第一次使用

首次进入世界时，游戏才建立完整物品表和配方表。插件在 CCL 和可选的 LibRecipeConfig 初始化后读取，首次导出不改变游戏数值。以后进入世界时补充新条目，保留已有配置和暂时未启用的 Mod 条目。

- `BepInEx/config/ModifyItemAttributes/items.json`：按物品 ID 查找并修改属性。
- `BepInEx/config/ModifyItemAttributes/recipes.json`：按产物 ID 加原配方指纹区分多种做法。同配方重排不影响匹配。原 Mod 更新配方内容后会产生新键，请对照后迁移修改。

`mod` 优先显示 CCL 所记录的所有者在 BepInEx 中的名称，查不到名称时使用所有者 GUID；CCL 没有记录所有者时，直接显示物品或产物 ID。`modId` 为所有者 GUID，没有时为 `null`。不要修改外层键、物品 `id`、来源或显示名称。

## 从背包编辑配方

进入「设置 → 物品与配方」，打开默认关闭的「调试：背包配方编辑器」。进入世界后打开普通背包，点右上角「配置配方」。按名称、产物 ID、材料 ID、特性或来源搜索。选择一条配方，在右侧修改，点「保存并应用」。关闭窗口不会自动保存；按 Esc 可关闭编辑器。

- 数量是正整数；普通物品状态和材料用量按 0–1 填写，例如 0.5 表示 50%。液体用量按 mL 填写。要使用两件相同材料，添加两行。
- 点击「物品 ID」可切换到「特性 ID」，再填写特性值。`itemId` 和 `qualityId` 二选一。使用游戏内部 ID，不要填写翻译名。分类可填 Materials、Tools、Medicine、Utilities、Food 或保留原配方的扩展分类。
- 「撤销编辑」重新读取当前生效的配方。「载入初始配方」取本次进世界时、本插件应用修改之前的配方，仍要点保存才生效。
- 手改配方产物 ID 时请同步检查材料中的 `ignoredId`：普通配方通常排除自己的产物，维修配方通常为 `null`。

## 编辑物品属性

退出游戏后用 UTF-8 文本编辑器修改已有条目，再启动游戏并进入世界。`null` 表示该属性没有值或不覆盖；数字 `0` 与 `false` 会保留。例：对已有背包把 `capacity` 改成 60、`maxWeightPerItem` 改成 12、`encumbranceReductionPercent` 改成 75，表示可装总重 60、单件最多 12、内容物仅计入 25% 负重。

| 字段 | 用途 |
| --- | --- |
| `weight`、`scaleWeightWithCondition` | 基础重量、是否随状态变化 |
| `decayMinutes`、`rotSpeed` | 腐坏分钟数，修改分钟会同步实际腐坏速度；设为 0 可关闭。特殊物品可直接调整速度。潮湿、世界倍率等仍按游戏规则计算 |
| `wearable`、`wearSlotId`、`desiredWearLimb` | 可穿戴、槽位、身体部位。参照同类装备的有效组合，不会新增穿戴贴图或组件 |
| `insulation`、`armor`、`hitDurabilityLossMultiplier` | 保温、护甲、受击耐久损耗倍率 |
| `capacity`、`maxWeightPerItem`、`encumbranceReductionPercent` | 已有容器的总重上限、单件上限、减重百分比（0–100） |
| `liquidCapacity` | 已有液体容器的液体容量，与背包容量独立 |
| `value`、`untradeable`、`combineable` | 价值、禁止交易、可合并 |

如果其他 Mod 或游戏逻辑在运行时动态改写同一数值（如电池驱动的容器），以最后写入的值为准。配置是本地的，未实现联机自动同步。

## 恢复与验证

更新已有 JSON 会保留上一版 `.bak`。外部修改冲突会阻止编辑器覆盖文件。若出现加载错误，查阅 BepInEx 日志；退出游戏、备份并移走相应 JSON 后，下次进入世界可重新生成。移走插件 DLL 并重启即可停用。

在本项目目录运行 `dotnet build -c Release` 生成插件；`dotnet run --project tests/Smoke.csproj -c Release` 使用 .NET 10 和本机游戏程序集执行离线测试。测试数据只写到测试输出目录，不碰游戏配置和存档。
