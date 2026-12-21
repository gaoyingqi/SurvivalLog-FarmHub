# 单个种植盆直接选种子和肥料

日期：2026-12-21

## 目标

点开「种植盆」页里的某个盆，直接选一种子、一种肥料。这个盆的种植、追肥、自动补种只按这个选择，不再走房间/楼层/全部预设。

## 非目标

- 不给单个盆做有序后备清单、保留数、按作物肥料。
- 不改机器人：机器人仍跟所在楼层预设。
- 不在盆详情里再提供「给这个盆绑某套命名预设」的芯片（旧存档里已经绑过的继续生效，直到玩家改掉）。
- 不批量给多个盆选同一种子。
- 不改「种植预设」页的编辑器。

## 已确认的规则

- 一种子 + 一种肥料（肥料可为「无」）。
- 与房间/楼层预设完全独立；种子不够或这个盆种不活就空着，不回退到预设。
- 收获或清理后自动补种；读档或外出回家后还没种过的盆仍留给玩家（沿用 `CropMemory.HadCrop`）。
- 光照或温度不够：不种，并在「下次种植」标明。

## 数据

在 `PresetBook` 增加按存档、按盆的选择，与现有 `Overrides`（盆 → 预设 id）分开：

```csharp
public sealed record PotPick(int SeedId, int FertId); // FertId 为 0 表示不追肥

// PresetBook 新增字段
IReadOnlyDictionary<string, IReadOnlyDictionary<long, PotPick>> Picks
```

`farm-hub.json` 保持 `version: 1`，增加 `picks`。缺该字段的旧文件照常读。

```json
{
  "version": 1,
  "presets": [],
  "uses": { "all": "p1" },
  "saves": { "slot-1": { "5": "p2" } },
  "picks": {
    "slot-1": {
      "12345": { "seed": 200, "fert": 301 }
    }
  }
}
```

读写约定：

- `seed` 必须是正整数，否则丢掉这条。
- `fert` 缺省或非法当作 0。
- 同一盆既有 `picks` 又有 `saves` 覆盖时，**picks 优先**。
- 写入一条 pick 时，清掉该盆在同一存档下的命名预设覆盖，避免两套数据并存。
- 点「房间或楼层预设」时，同时删掉该盆的 pick 和命名覆盖。
- 没有存档键（`SaveKey == null`）时拒绝写入，提示先保存游戏。

`FakeGame.Book(...)` 增加可选的 picks 参数，默认空。

## 生效顺序

种植、追肥、自动补种、窗口/HUD 预览共用同一查找：

1. 该存档下这个盆的 `PotPick`
2. 该存档下这个盆的命名预设覆盖（旧数据）
3. 房间
4. 楼层
5. `all`

有 `PotPick` 时，命名预设的种子清单、肥料顺序、自动补种开关、跳过不适合作物开关都不作用于这个盆。

机器人继续只用 `PresetForFloor`，不读 `PotPick`。被机器人占用的盆本来就不会被玩家种植路径种（`CanPlant` 要求 `RobotId == 0`）。

## 种植 / 追肥 / 自动补种

在 `Picks` 增加入口，`FarmRun.Plan` / `FarmView.Plan` / `HudView.Replants` 都走它，不再各自 `PresetFor` 再 `Seed`：

```csharp
PlantChoice? ForPlanting(Pot pot, PotKind kind, PresetBook book, FarmWorld world, IDictionary<int, int> reserved)
int ForFertilizing(Pot pot, PotKind kind, PresetBook book, FarmWorld world, IDictionary<int, int> reserved)
```

`PotPick` 的种植规则：

- 保留数为 0。
- 作物对这个盆太大、目录里没有、或 `pot.Unsuitable` 含该作物：不种。
- 现有数量不够装满这个盆：不种。
- 肥料为 0：种但不追肥。
- 肥料非 0 且库存够：种并带上该肥料（占用量和现有预设一样，按盆容量扣）。
- 肥料非 0 但库存不够：仍种，肥料当 0（与现有预设「肥用完仍种」一致）。
- 同一轮多盆共享库存：走现有 `reserved`。

`PotPick` 的追肥（生长中且当前无肥）：

- 肥料为 0：不追肥。
- 肥料非 0 且库存够：用这一瓶，不管盆里现在是什么作物。
- 库存不够：不追肥，不回退到房间预设。

自动补种：

- 有 `PotPick` 的盆视为「会自动补种」（等价于预设勾了 AutoReplant）。
- 仍要求 `CropMemory.HadCrop`，以及失败后一分钟内不重试。
- `FarmSession.RunAuto` 在「家里没有机器人且 `HasAutoReplant` 为 false」时整段跳过。因此除现有「任一命名预设勾了自动补种」外，**当前存档下只要有一条 pick** 也必须让这段跑起来。不要用其它存档的 pick 充当这个信号。实现上可给 `HasAutoReplant` 增加存档键，或在 session 里额外判断 `book` 对该 `SaveKey` 是否有 pick。

单盆种植失败文案：

- 没有 pick 也没有预设：沿用「没有种植预设」。
- 有 pick 但种不了（不够 / 太大 / 种不活）：「{盆名}没有可用的种子（已为该种植盆单独选择）。」不套用预设名。

状态栏（选择成功）：

- 记下种子：「这个种植盆下次种{作物}，肥料{肥料名}。」
- 肥料为无：「这个种植盆下次种{作物}，不追肥。」
- 清掉选择：沿用「现在使用所在房间或楼层预设的种植盆：1 个。」

## 窗口

「种植盆」页右侧详情，「这个种植盆」替换现有预设名芯片。点芯片立刻发给插件，无保存键。

未选自己的种子时：

- 第一行：当前命名预设名 +「来自所在房间/楼层/全部」（或「无」）。
- 芯片：「房间或楼层预设」（选中）+ 能装进这个盆的种子（你有的排前；当前 pick 的种子即使数量为 0 也列出）。
- 不显示肥料行。

已有 `PotPick` 时：

- 第一行：作物名 · 肥料名（或「无肥料」）+「为该种植盆单独选择」。
- 「房间或楼层预设」取消选中；点它发送清选择。
- 当前种子芯片选中；再点别的种子只换种子、保留肥料。
- 显示肥料芯片：「无肥料」+ 目录里全部肥料（与机器人页相同；芯片上标拥有数量）。

其它：

- 格数不够的种子不列出。
- 光照/温度种不活的仍列出；选中后「下次种植」标明不会种。
- 种子超过现有 `MAX_ADD`（30）时加搜索，行为与预设编辑器添加种子相同。
- 未存档：芯片 disabled，提示「保存一次游戏后即可为每个种植盆选择种子和肥料。」
- 「下次种植」：有 pick 时只显示这一种子（不够 / 种不活 / 太大要标出来）；否则仍显示预设清单。
- 左侧空盆行「下次：…」继续用 `pot.next`，由 Plan 填 pick。
- 房间分组标题显示房间级预设名：用该盆在**忽略 pick 和单盆命名覆盖**时的房间/楼层/`all` 预设。不要把第一个盆的 pick 作物名写到房间标题上。
- 页面命令：`slmod|farmhub|potpick|{potId}|{seedId}|{fertId}`。`seedId == 0` 表示清选择（忽略 fert）。畸形消息整条忽略。

窗口 JSON（每个 pot）：

- `from`: `"pick"` | `"pot"` | `"room"` | `"floor"` | `"all"` | `""`
- `preset`: 命名预设 id。`from === "pick"` 时仍填房间/楼层/`all` 的 id，供房间标题使用。
- `ownSeed` / `ownFert`：有 pick 时为物品 id，否则为 0。

## 兼容

- 旧 `saves` 单盆预设覆盖继续种植；界面不再提供设置入口。玩家选种子或点「房间或楼层预设」后，这条覆盖被清掉。
- 现有 `assign` 命令保留并继续工作（测试与旧页面不必立刻删），新界面不再发出它。
- `farm-hub.json` 读失败时的 stand-in、不覆盖原文件，行为不变。

## 测试（TDD）

核心逻辑用现有 `dotnet test tests/FarmHub.Tests`，不需要游戏。

至少覆盖：

1. JSON 读写：有 picks 的书 round-trip；无 `picks` 的旧文件仍能读；坏的 seed 条目丢掉。
2. 查找：pick 优先于单盆预设覆盖、房间、楼层、`all`。
3. 写入 pick 会清掉同盆的命名覆盖；seed=0 清 pick 和覆盖。
4. 无存档键：`BookEdits` 不改书，消息为先保存游戏。
5. `Picks.ForPlanting`：正常种；太大 / 种不活 / 种子不够 → null；肥不够仍种、fert=0。
6. `Picks.ForFertilizing`：用 pick 的肥；肥为 0 或不够 → 0；不读房间预设。
7. `FarmRun.Plant` / `Auto`：有 pick 且 `HadCrop` 会补种；命名预设未勾自动补种也不影响。
8. 自动补种门闩：当前存档有 pick、没有任何 AutoReplant 预设、家里没有机器人时，`Auto` 仍会给已种过的空盆补种。其它存档的 pick 不算。
9. `FarmView`：`from` 为 `pick`，带 `ownSeed`/`ownFert`，`next` 为该种子。
10. `PageCommand.Parse("potpick|5|200|301")`；`potpick|5|0|0` 为清除；畸形忽略。
11. `page.js`：点种子发出 `potpick`；未存档按钮 disabled；跟房间走时不显示肥料行。

## 文档

实现后更新：

- `README.md` / `STEAM.md` / `NEXUS.md`：说明可在种植盆详情为单个盆选种子和肥料。
- `CHANGELOG.md`：新版本条目。
- `Texts.cs` 与 `page.js` 的英文 fallback 同步。

## 风险

- `HasAutoReplant` 漏改会导致「家里没机器人、预设没勾自动补种、但盆上选了种子」时永不补种。
- 房间标题若仍用第一个盆的 `preset` 且 `from` 为 pick，可能显示错。必须在 View 里分开「种植用的来源」和「房间级预设」。
- 旧界面测试 `A_pot_takes_a_preset_of_its_own_from_its_detail` 要改成点种子发 `potpick`，或保留 `assign` 解析测试、另加页面测试。
