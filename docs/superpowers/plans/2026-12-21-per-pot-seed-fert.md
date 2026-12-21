# 单个种植盆直接选种子和肥料 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 点开种植盆详情，直接为这个盆选一种子和一种肥料；种植、追肥、自动补种只按这个选择，完全独立于房间/楼层预设。

**Architecture:** 在 `PresetBook` 增加按存档、按盆的 `PotPick`（种子 id + 肥料 id），写入现有 `farm-hub.json` 的 `picks`。`Picks.ForPlanting` / `ForFertilizing` 是唯一入口：有 pick 就用它，否则走现有命名预设。窗口把「这个种植盆」的预设名芯片换成种子/肥料芯片，命令为 `potpick|{potId}|{seedId}|{fertId}`。

**Tech Stack:** C# / .NET 8、BepInEx 插件、嵌入的 `page.js`、xUnit（`dotnet test tests/FarmHub.Tests`）。不需要启动游戏。

**Spec:** `docs/superpowers/specs/2026-12-21-per-pot-seed-fert-design.md`

## Global Constraints

- 一种子 + 一种肥料（`FertId == 0` 表示不追肥）；无后备清单、无保留数。
- 有 pick 时不回退到房间/楼层/全部预设；种子不够、太大或光照/温度种不活就空着。
- 有 pick 的盆自动补种，但仍要求 `CropMemory.HadCrop`。
- 机器人不读 pick，继续 `PresetForFloor`。
- 旧 `saves` 单盆预设覆盖继续生效，直到玩家选种子或点「房间或楼层预设」。
- 现有 `assign` 命令保留；新界面不再发出它。
- 字典字段名用 `PotPicks`（规格里的 `Picks`），避免和静态类 `Picks` 撞名。查找方法仍叫 `PickFor`。
- 新增 public API 的 XML 注释用简体中文；不要改现有英文注释。
- `page.js` 的 `ENGLISH` 与 `Texts.Page` 键和英文必须完全一致（`TextsTests.Page_js_falls_back_to_exactly_the_english_words_the_plugin_sends`）。
- 验证命令：`dotnet test tests/FarmHub.Tests`。不得声称通过除非命令输出显示通过。

---

## File map

| 文件 | 职责 |
|------|------|
| `src/FarmHub/Core/Presets.cs` | `PotPick` 记录；`PresetBook.PotPicks` / `PickFor` / `SetPick` / `HasPicks` |
| `src/FarmHub/Core/PresetJson.cs` | 读写 `picks` |
| `src/FarmHub/Core/Warmup.cs` | `new PresetBook` 补第四个参数 |
| `tests/FarmHub.Tests/FakeGame.cs` | `Book(...)` 补空 `PotPicks` |
| `src/FarmHub/Core/PageCommand.cs` | `PotPick` 命令 |
| `src/FarmHub/Core/BookEdits.cs` | `SetPick` 编辑与文案 |
| `src/FarmHub/Core/Texts.cs` | 状态栏与页面词条 |
| `src/FarmHub/Adapters/FarmSession.cs` | 处理 `PageCommand.PickPot`；`HasAutoReplant(book, saveKey)` |
| `src/FarmHub/Core/Picks.cs` | `ForPlanting` / `ForFertilizing` |
| `src/FarmHub/Core/FarmRun.cs` | 种植/追肥/自动补种走新入口 |
| `src/FarmHub/Core/FarmView.cs` | `from: pick`、`ownSeed`/`ownFert`、`unsuitable`；Plan 走新入口 |
| `src/FarmHub/Core/HudView.cs` | `Replants` 走 `ForPlanting` |
| `src/FarmHub/page.js` | 盆详情种子/肥料芯片 |
| `README.md` / `STEAM.md` / `NEXUS.md` / `CHANGELOG.md` / `Plugin.cs` | 说明与版本 0.5.18 |

---

### Task 1: PresetBook 存 pick，JSON 读写

**Files:**
- Modify: `src/FarmHub/Core/Presets.cs`
- Modify: `src/FarmHub/Core/PresetJson.cs`
- Modify: `src/FarmHub/Core/Warmup.cs:26`
- Modify: `tests/FarmHub.Tests/FakeGame.cs:96-99`
- Test: `tests/FarmHub.Tests/PresetBookTests.cs`

**Interfaces:**
- Consumes: 现有 `PresetBook(Presets, Uses, Overrides)`
- Produces:
  - `public sealed record PotPick(int SeedId, int FertId);`
  - `PresetBook(..., IReadOnlyDictionary<string, IReadOnlyDictionary<long, PotPick>> PotPicks)`
  - `PotPick? PickFor(string? saveKey, long potId)`
  - `bool HasPicks(string? saveKey)`
  - `PresetBook SetPick(string saveKey, long potId, PotPick? pick)` — `pick == null` 或 `SeedId <= 0` 表示清除
  - `Assign` 在写覆盖的同时清掉这些盆的 pick
  - `PresetJson` 读写 `picks`

- [ ] **Step 1: 写失败测试**

在 `PresetBookTests.cs` 追加（沿用文件里已有的 `A`/`B`/`Book`/`P`）：

```csharp
[Fact]
public void A_pot_pick_is_kept_per_save_and_beats_a_named_override()
{
    var book = Book(A, B)
        .Assign("slot-1", new long[] { 5 }, "p2")
        .SetPick("slot-1", 5, new PotPick(WheatSeed, Super));

    Assert.Equal(new PotPick(WheatSeed, Super), book.PickFor("slot-1", 5));
    Assert.Null(book.OverrideFor("slot-1", 5));
    Assert.Null(book.PickFor("slot-2", 5));
    Assert.True(book.HasPicks("slot-1"));
    Assert.False(book.HasPicks("slot-2"));
    Assert.False(book.HasPicks(null));
}

[Fact]
public void Clearing_a_pick_and_assigning_a_preset_forget_each_other()
{
    var picked = Book(A, B).SetPick("slot-1", 5, new PotPick(WheatSeed, 0));
    var cleared = picked.SetPick("slot-1", 5, null);
    var assigned = picked.Assign("slot-1", new long[] { 5 }, "p2");

    Assert.Null(cleared.PickFor("slot-1", 5));
    Assert.Null(cleared.OverrideFor("slot-1", 5));
    Assert.Null(assigned.PickFor("slot-1", 5));
    Assert.Equal("p2", assigned.OverrideFor("slot-1", 5));
}

[Fact]
public void The_preset_file_reads_picks_and_drops_a_pick_with_no_seed()
{
    var book = Book(A).SetPick("slot-1", 5, new PotPick(WheatSeed, Super));
    var read = PresetJson.ReadBook(PresetJson.WriteBook(book));
    var old = PresetJson.ReadBook("{\"version\":1,\"presets\":[{\"id\":\"p1\",\"name\":\"My farm\"}],\"uses\":{\"all\":\"p1\"}}");
    var bad = PresetJson.ReadBook("{\"version\":1,\"presets\":[{\"id\":\"p1\",\"name\":\"A\"}],\"uses\":{\"all\":\"p1\"},\"picks\":{\"slot-1\":{\"5\":{\"seed\":0,\"fert\":1},\"6\":{\"seed\":200}}}}");

    Assert.NotNull(read);
    Assert.Equal(PresetJson.WriteBook(book), PresetJson.WriteBook(read!));
    Assert.Equal(new PotPick(WheatSeed, Super), read.PickFor("slot-1", 5));
    Assert.NotNull(old);
    Assert.False(old!.HasPicks("slot-1"));
    Assert.Null(bad!.PickFor("slot-1", 5));
    Assert.Equal(new PotPick(WheatSeed, 0), bad.PickFor("slot-1", 6));
}
```

把现有 `The_preset_file_reads_back_exactly_what_was_written` 留着：它现在构造 `new PresetBook` 三参数，Task 1 改完后仍应 round-trip（空 `PotPicks`）。

- [ ] **Step 2: 跑测试，确认失败**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PresetBookTests.A_pot_pick"`

Expected: 编译失败，`SetPick` / `PotPick` 不存在。

- [ ] **Step 3: 最小实现**

在 `Presets.cs` 的 `FarmPreset` 之后、`PresetBook` 之前加入：

```csharp
/// <summary>一个种植盆自己的种子和肥料。FertId 为 0 表示不追肥。</summary>
public sealed record PotPick(int SeedId, int FertId);
```

`PresetBook` 记录增加第四项：

```csharp
public sealed record PresetBook(
    IReadOnlyList<FarmPreset> Presets,
    IReadOnlyDictionary<string, string> Uses,
    IReadOnlyDictionary<string, IReadOnlyDictionary<long, string>> Overrides,
    IReadOnlyDictionary<string, IReadOnlyDictionary<long, PotPick>> PotPicks)
```

`First` 的 `new` 补上 `new Dictionary<string, IReadOnlyDictionary<long, PotPick>>()`。

```csharp
public PotPick? PickFor(string? saveKey, long potId) =>
    saveKey != null && PotPicks.TryGetValue(saveKey, out var pots) && pots.TryGetValue(potId, out var pick) ? pick : null;

public bool HasPicks(string? saveKey) =>
    saveKey != null && PotPicks.TryGetValue(saveKey, out var pots) && pots.Count > 0;

/// <summary>记下或清掉这个存档里一个盆的种子和肥料。写入时清掉该盆的命名预设覆盖。</summary>
public PresetBook SetPick(string saveKey, long potId, PotPick? pick)
{
    var picks = CopyPots(PotPicks, saveKey);
    var overrides = CopyIds(Overrides, saveKey);

    if (pick == null || pick.SeedId <= 0)
    {
        picks.Remove(potId);
        overrides.Remove(potId);
    }
    else
    {
        picks[potId] = pick;
        overrides.Remove(potId);
    }

    return this with
    {
        PotPicks = WithSave(PotPicks, saveKey, picks),
        Overrides = WithSave(Overrides, saveKey, overrides),
    };
}
```

把 `Assign` 改成：写完 overrides 之后，从该存档的 `PotPicks` 里删掉同样的 `potIds`（`presetId` 为空时也删 pick，这样「房间或楼层预设」一条路清干净）。抽两个小私有方法 `CopyIds` / `CopyPots` / `WithSave`，避免和 `Assign` 复制字典的代码重复；保持现有 `Assign` 的公开签名不变。

`Delete` 的 `with` 不必动 `PotPicks`（pick 不引用预设 id）。

`PresetJson.ReadBook`：在读完 `saves` 后读 `picks`：

```csharp
var potPicks = new Dictionary<string, IReadOnlyDictionary<long, PotPick>>();

if (root["picks"] is JsonObject pickSaves)
{
    foreach (var (save, pots) in pickSaves)
    {
        if (pots is not JsonObject potObject) continue;

        var read = new Dictionary<long, PotPick>();

        foreach (var (key, value) in potObject)
        {
            if (!long.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var potId)) continue;

            var seed = value is JsonObject obj ? Int(obj["seed"]) : Int(value);
            var fert = value is JsonObject obj2 ? Int(obj2["fert"]) ?? 0 : 0;

            if (seed is > 0) read[potId] = new PotPick(seed.Value, fert < 0 ? 0 : fert);
        }

        if (read.Count > 0) potPicks[save] = read;
    }
}

return new PresetBook(..., overrides, potPicks);
```

`WriteBook`：在 `saves` 对象结束后、根对象结束前写 `picks`，格式与规格一致；空存档、空盆表省略（和现在的 `saves` 一样）。每个盆写 `{"seed":n,"fert":n}`。

`FakeGame.Book`：

```csharp
public static PresetBook Book(params FarmPreset[] presets) => new(
    presets,
    new Dictionary<string, string> { [PresetBook.AllUse] = presets[0].Id },
    new Dictionary<string, IReadOnlyDictionary<long, string>>(),
    new Dictionary<string, IReadOnlyDictionary<long, PotPick>>());
```

`Warmup.cs` 的 `new PresetBook(...)` 同样补第四个空字典。

- [ ] **Step 4: 跑测试，确认通过**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PresetBookTests"`

Expected: 全部 PASS。若 `The_preset_file_reads_back_exactly_what_was_written` 因 JSON 多了空 `picks: {}` 失败，Write 时省略空对象即可。

- [ ] **Step 5: Commit**

```bash
git add src/FarmHub/Core/Presets.cs src/FarmHub/Core/PresetJson.cs src/FarmHub/Core/Warmup.cs tests/FarmHub.Tests/FakeGame.cs tests/FarmHub.Tests/PresetBookTests.cs
git commit -m "$(cat <<'EOF'
feat: store per-pot seed and fertilizer picks in farm-hub.json
EOF
)"
```

---

### Task 2: `potpick` 命令与 BookEdits

**Files:**
- Modify: `src/FarmHub/Core/PageCommand.cs`
- Modify: `src/FarmHub/Core/BookEdits.cs`
- Modify: `src/FarmHub/Core/Texts.cs`
- Modify: `src/FarmHub/Adapters/FarmSession.cs`（`switch` 增加一臂）
- Test: `tests/FarmHub.Tests/PageCommandTests.cs`
- Test: `tests/FarmHub.Tests/PresetBookTests.cs`（或新建 `BookEdits` 测例仍放这个文件，它已有 `Picking_a_preset_for_a_pot_needs_a_saved_game`）

**Interfaces:**
- Consumes: `PresetBook.SetPick`、`PickFor`
- Produces:
  - `PageCommand.PickPot(long PotId, int SeedId, int FertId)` — 不要叫 `PotPick`，会和 `FarmHub.Core.PotPick` 撞名
  - `BookEdits.SetPick(PresetBook book, string? saveKey, PageCommand.PickPot pick, bool isChinese, string? cropName, string? fertName)`
  - `Texts.PickedPot` / `PickedPotNoFert`（Phrase，两个槽位/一个槽位）
  - `Texts.NoSave` 继续用于无存档

- [ ] **Step 1: 写失败测试**

`PageCommandTests.cs` 的 `Each_press_is_understood` 增加：

```csharp
Assert.Equal(new PageCommand.PickPot(5, 200, 301), Parse("potpick|5|200|301"));
Assert.Equal(new PageCommand.PickPot(-3, 0, 0), Parse("potpick|-3|0|0"));
```

`A_malformed_message_is_ignored` 的 InlineData 增加：

```
[InlineData("potpick|5|200")]
[InlineData("potpick|x|200|0")]
[InlineData("potpick|5|-1|0")]
```

`PresetBookTests.cs` 增加：

```csharp
[Fact]
public void Setting_a_pot_pick_needs_a_saved_game_and_names_the_crop()
{
    var none = BookEdits.SetPick(Book(A), null, new PageCommand.PickPot(1, WheatSeed, Super), isChinese: false, "Wheat", "Super Fertilizer");
    var saved = BookEdits.SetPick(Book(A), "slot-1", new PageCommand.PickPot(1, WheatSeed, Super), isChinese: false, "Wheat", "Super Fertilizer");
    var noFert = BookEdits.SetPick(Book(A), "slot-1", new PageCommand.PickPot(1, WheatSeed, 0), isChinese: false, "Wheat", null);
    var reset = BookEdits.SetPick(saved.Book!, "slot-1", new PageCommand.PickPot(1, 0, 0), isChinese: false, null, null);

    Assert.Null(none.Book);
    Assert.Equal(Texts.NoSave.En, none.Message);
    Assert.Equal(new PotPick(WheatSeed, Super), saved.Book!.PickFor("slot-1", 1));
    Assert.Equal("This pot will plant Wheat with Super Fertilizer.", saved.Message);
    Assert.Equal("This pot will plant Wheat with no fertilizer.", noFert.Message);
    Assert.Null(reset.Book!.PickFor("slot-1", 1));
    Assert.Equal(Texts.AssignedDefault.Say(false, 1), reset.Message);
}
```

- [ ] **Step 2: 跑测试，确认失败**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PageCommandTests|FullyQualifiedName~Setting_a_pot_pick"`

Expected: `PotPick` 命令不存在。

- [ ] **Step 3: 最小实现**

`PageCommand.cs` 在 `Assign` 旁：

```csharp
/// <summary>给一个种植盆记下种子和肥料。SeedId 为 0 表示改回房间或楼层预设。</summary>
public sealed record PickPot(long PotId, int SeedId, int FertId) : PageCommand;
```

Parse 增加（`TryCount` 不允许负数，肥料和种子都用它；盆 id 用 `TryId`）：

```
("potpick", 4) when TryId(parts[1], out var potId) && TryCount(parts[2], out var seedId) && TryCount(parts[3], out var fertId)
    => new PickPot(potId, seedId, fertId),
```

`Texts.cs` 在 `AssignedDefault` 旁：

```csharp
public static readonly Phrase PickedPot = new("This pot will plant {0} with {1}.", "这个种植盆下次种{0}，肥料{1}。");
public static readonly Phrase PickedPotNoFert = new("This pot will plant {0} with no fertilizer.", "这个种植盆下次种{0}，不追肥。");
```

`BookEdits.SetPick`：

```csharp
public static BookEdit SetPick(PresetBook book, string? saveKey, PageCommand.PickPot pick, bool isChinese, string? cropName, string? fertName)
{
    if (saveKey == null) return new BookEdit(null, Texts.NoSave.Pick(isChinese));

    if (pick.SeedId == 0)
        return new BookEdit(book.SetPick(saveKey, pick.PotId, null), Texts.AssignedDefault.Say(isChinese, 1));

    var next = book.SetPick(saveKey, pick.PotId, new PotPick(pick.SeedId, pick.FertId));
    var crop = string.IsNullOrEmpty(cropName) ? pick.SeedId.ToString(CultureInfo.InvariantCulture) : cropName;
    var message = pick.FertId == 0
        ? Texts.PickedPotNoFert.Say(isChinese, crop)
        : Texts.PickedPot.Say(isChinese, crop, string.IsNullOrEmpty(fertName) ? pick.FertId.ToString(CultureInfo.InvariantCulture) : fertName);

    return new BookEdit(next, message);
}
```

需要 `using System.Globalization;`（若文件还没有）。

`FarmSession.Handle` 在 `Assign` 旁：

```csharp
case PageCommand.PickPot pick:
    Keep(BookEdits.SetPick(Book(), SaveSlot.CurrentKey(), pick, IsChinese,
        _lastWorld?.Catalog.CropOf(pick.SeedId)?.Name,
        pick.FertId == 0 ? null : _lastWorld?.Catalog.ItemName(pick.FertId)));
    break;
```

- [ ] **Step 4: 跑测试，确认通过**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PageCommandTests|FullyQualifiedName~PresetBookTests|FullyQualifiedName~TextsTests"`

Expected: PASS。`TextsTests` 检查新 Phrase 中英槽位一致。

- [ ] **Step 5: Commit**

```bash
git add src/FarmHub/Core/PageCommand.cs src/FarmHub/Core/BookEdits.cs src/FarmHub/Core/Texts.cs src/FarmHub/Adapters/FarmSession.cs tests/FarmHub.Tests/PageCommandTests.cs tests/FarmHub.Tests/PresetBookTests.cs
git commit -m "$(cat <<'EOF'
feat: accept potpick commands to set a pot's seed and fertilizer
EOF
)"
```

---

### Task 3: Picks.ForPlanting / ForFertilizing

**Files:**
- Modify: `src/FarmHub/Core/Picks.cs`
- Test: `tests/FarmHub.Tests/PicksTests.cs`

**Interfaces:**
- Consumes: `PresetBook.PickFor`、`PotPick`、现有 `Seed` / `Fertilizer` / `Fits` / `Available` / `Reserve`
- Produces:
  - `PlantChoice? ForPlanting(Pot pot, PotKind kind, PresetBook book, FarmWorld world, IDictionary<int, int> reserved)`
  - `int ForFertilizing(Pot pot, PotKind kind, PresetBook book, FarmWorld world, IDictionary<int, int> reserved)` — 生长中追肥用的肥料 id，0 表示不追

- [ ] **Step 1: 写失败测试**

`PicksTests.cs` 追加：

```csharp
private static PresetBook WheatBook() => Book(Preset("p1", new() { [2] = new[] { Step(WheatSeed) } }, ferts: new[] { Basic }));

[Fact]
public void A_pot_pick_plants_its_seed_and_skips_the_preset()
{
    var book = WheatBook().SetPick("slot-1", 1, new PotPick(TomatoSeed, Super));
    var world = World((TomatoSeed, 2), (WheatSeed, 9), (Super, 9), (Basic, 9));
    var reserved = new Dictionary<int, int>();

    Assert.Equal(new PlantChoice(TomatoSeed, Tomato, 1, Super), Picks.ForPlanting(P(1), SmallPot, book, world, reserved));
}

[Fact]
public void A_pot_pick_is_not_planted_when_the_seed_cannot()
{
    var book = WheatBook().SetPick("slot-1", 1, new PotPick(MelonSeed, 0));
    var world = World((MelonSeed, 9), (WheatSeed, 9));

    Assert.Null(Picks.ForPlanting(P(1), SmallPot, book, world, new Dictionary<int, int>()));
    Assert.Null(Picks.ForPlanting(P(1, unsuitable: Tomato), SmallPot, book.SetPick("slot-1", 1, new PotPick(TomatoSeed, 0)), World((TomatoSeed, 2), (WheatSeed, 9)), new Dictionary<int, int>()));
    Assert.Null(Picks.ForPlanting(P(1), SmallPot, book.SetPick("slot-1", 1, new PotPick(TomatoSeed, 0)), World((TomatoSeed, 0), (WheatSeed, 9)), new Dictionary<int, int>()));
}

[Fact]
public void A_pot_pick_still_plants_when_its_fertilizer_is_out()
{
    var book = WheatBook().SetPick("slot-1", 1, new PotPick(WheatSeed, Super));
    var choice = Picks.ForPlanting(P(1), SmallPot, book, World((WheatSeed, 2)), new Dictionary<int, int>());

    Assert.Equal(new PlantChoice(WheatSeed, Wheat, 2, 0), choice);
}

[Fact]
public void Fertilizing_a_picked_pot_uses_only_its_fertilizer()
{
    var book = WheatBook().SetPick("slot-1", 1, new PotPick(WheatSeed, Super));
    var growing = P(1, state: PotState.Growing, plant: Wheat);
    var reserved = new Dictionary<int, int>();

    Assert.Equal(Super, Picks.ForFertilizing(growing, SmallPot, book, World((Super, 2), (Basic, 9)), reserved));
    Assert.Equal(0, Picks.ForFertilizing(growing, SmallPot, book.SetPick("slot-1", 1, new PotPick(WheatSeed, 0)), World((Basic, 9)), new Dictionary<int, int>()));
    Assert.Equal(0, Picks.ForFertilizing(growing, SmallPot, book, World((Super, 0), (Basic, 9)), new Dictionary<int, int>()));
}

[Fact]
public void Without_a_pick_the_named_preset_is_used()
{
    var book = WheatBook();
    var world = World((WheatSeed, 2), (Basic, 2));

    Assert.Equal(WheatSeed, Picks.ForPlanting(P(1), SmallPot, book, world, new Dictionary<int, int>())?.SeedItemId);
    Assert.Equal(Basic, Picks.ForFertilizing(P(1, state: PotState.Growing, plant: Wheat), SmallPot, book, world, new Dictionary<int, int>()));
}
```

- [ ] **Step 2: 跑测试，确认失败**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PicksTests.A_pot_pick"`

Expected: `ForPlanting` 不存在。

- [ ] **Step 3: 最小实现**

在 `Picks` 类、`Seed` 方法之前：

```csharp
/// <summary>这个盆下次种什么：有自己的选择就用它，否则用命名预设。</summary>
public static PlantChoice? ForPlanting(Pot pot, PotKind kind, PresetBook book, FarmWorld world, IDictionary<int, int> reserved)
{
    if (book.PickFor(world.SaveKey, pot.Id) is { } pick) return FromPick(pot, kind, pick, world, reserved);

    var preset = book.PresetFor(world.SaveKey, pot);

    return preset == null ? null : Seed(pot, kind, preset, world, reserved);
}

/// <summary>生长中的盆追哪瓶肥：有自己的选择就只用那瓶，否则用命名预设。</summary>
public static int ForFertilizing(Pot pot, PotKind kind, PresetBook book, FarmWorld world, IDictionary<int, int> reserved)
{
    if (book.PickFor(world.SaveKey, pot.Id) is { } pick)
    {
        if (pick.FertId == 0) return 0;

        var available = Available(world, reserved, pick.FertId);

        if (available <= 0) return 0;

        Reserve(reserved, pick.FertId, System.Math.Min(kind.Capacity, available));

        return pick.FertId;
    }

    var preset = book.PresetFor(world.SaveKey, pot);

    return preset == null ? 0 : Fertilizer(pot.PlantId, kind.Capacity, preset, world, reserved);
}

private static PlantChoice? FromPick(Pot pot, PotKind kind, PotPick pick, FarmWorld world, IDictionary<int, int> reserved)
{
    var crop = world.Catalog.CropOf(pick.SeedId);

    if (crop == null || !Fits(crop, kind.Capacity) || pot.Unsuitable.Contains(crop.PlantId)) return null;

    var count = kind.Capacity / crop.Size;

    if (Available(world, reserved, pick.SeedId) < count) return null;

    var fertId = 0;

    if (pick.FertId != 0)
    {
        var available = Available(world, reserved, pick.FertId);

        if (available > 0)
        {
            fertId = pick.FertId;
            Reserve(reserved, pick.FertId, System.Math.Min(kind.Capacity, available));
        }
    }

    Reserve(reserved, pick.SeedId, count);

    return new PlantChoice(pick.SeedId, crop.PlantId, count, fertId);
}
```

`FakeGame.World` 的 `SaveKey` 默认 `"slot-1"`，测试里 `SetPick("slot-1", 1, ...)` 才能命中。

- [ ] **Step 4: 跑测试，确认通过**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PicksTests"`

Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/FarmHub/Core/Picks.cs tests/FarmHub.Tests/PicksTests.cs
git commit -m "$(cat <<'EOF'
feat: pick a pot's own seed and fertilizer ahead of named presets
EOF
)"
```

---

### Task 4: FarmRun 种植、追肥、自动补种

**Files:**
- Modify: `src/FarmHub/Core/FarmRun.cs`
- Modify: `src/FarmHub/Core/Texts.cs`（`NoSeedForPick`）
- Modify: `src/FarmHub/Core/FarmMessages.cs`（若用新 outcome；推荐复用 `NoSeedFor` 但换 Phrase）
- Modify: `src/FarmHub/Adapters/FarmSession.cs`（`HasAutoReplant(book, world.SaveKey)`）
- Test: `tests/FarmHub.Tests/FarmRunTests.cs`
- Test: `tests/FarmHub.Tests/RefreshCostTests.cs`（现有 `HasAutoReplant(book)` 无 saveKey 的测例必须继续通过）

**Interfaces:**
- Consumes: `Picks.ForPlanting` / `ForFertilizing`、`PresetBook.PickFor` / `HasPicks`
- Produces:
  - `HasAutoReplant(PresetBook book, string? saveKey)`：任一预设 `AutoReplant`，或 `book.HasPicks(saveKey)`
  - 保留 `HasAutoReplant(PresetBook book)` 调用 `HasAutoReplant(book, null)`，旧测试不变
  - `IsAutoReplanted`：`PickFor` 非空视为会自动补种
  - `PlantOne` / `PlantWhere` / `Fertilize` / `Plan` 的调用方改走 `ForPlanting`/`ForFertilizing`（`Plan` 在 Task 5）
  - `Texts.NoSeedForPick`

- [ ] **Step 1: 写失败测试**

`FarmRunTests.cs` 追加：

```csharp
[Fact]
public void Planting_one_picked_pot_uses_its_seed_and_says_so_when_none_is_left()
{
    var game = new FakeGame { Stock = { [TomatoSeed] = 2, [WheatSeed] = 9 } };
    var book = WheatEverywhere().SetPick("slot-1", 1, new PotPick(TomatoSeed, 0));

    game.Pots.Add(P(1));

    Assert.Equal("Planting Tomato in the Small Planter.", Say(FarmRun.Plant(game, book, new long[] { 1 })));
    Assert.Equal(TomatoSeed, game.Planted.Single().SeedId);

    game.Stock[TomatoSeed] = 0;

    Assert.Equal("No seed left for the Small Planter (picked for this pot).", Say(FarmRun.Plant(game, book, new long[] { 1 })));
}

[Fact]
public void Auto_replant_plants_a_picked_pot_even_when_the_preset_does_not_ask()
{
    var game = new FakeGame { Stock = { [TomatoSeed] = 2, [WheatSeed] = 9 } };
    var book = WheatEverywhere().SetPick("slot-1", 1, new PotPick(TomatoSeed, 0));
    var retryAt = new Dictionary<long, double>();

    game.Pots.Add(P(1));

    Assert.True(FarmRun.HasAutoReplant(book, "slot-1"));
    Assert.False(FarmRun.HasAutoReplant(book, "slot-2"));
    Assert.False(FarmRun.HasAutoReplant(WheatEverywhere()));
    Assert.True(FarmRun.HasAutoWork(game.World, book, 0, retryAt, Grown(game), isKeepingRobotsStocked: false));
    Assert.Equal("Auto replant: planting 1 pot.", Say(FarmRun.Auto(game, book, 0, retryAt, Grown(game), isKeepingRobotsStocked: false)));
    Assert.Equal(TomatoSeed, game.Planted.Single().SeedId);
}

[Fact]
public void Fertilize_uses_a_pot_pick_and_does_not_fall_back_to_the_preset()
{
    var game = new FakeGame { Stock = { [Super] = 4, [Basic] = 9 } };
    var book = WheatEverywhere().SetPick("slot-1", 1, new PotPick(WheatSeed, Super));

    game.Pots.Add(P(1, state: PotState.Growing, plant: Wheat));

    Assert.Equal("Fertilizing 1 pot.", Say(FarmRun.Fertilize(game, book, null)));
    Assert.Equal(new[] { (1L, Super) }, game.Fertilized);
}
```

- [ ] **Step 2: 跑测试，确认失败**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~FarmRunTests.Planting_one_picked|FullyQualifiedName~FarmRunTests.Auto_replant_plants_a_picked|FullyQualifiedName~FarmRunTests.Fertilize_uses_a_pot"`

Expected: 种下小麦（预设）或 `HasAutoReplant` 重载不存在。

- [ ] **Step 3: 最小实现**

`Texts.NoSeedForPick`：

```csharp
public static readonly Phrase NoSeedForPick = new("No seed left for the {0} (picked for this pot).", "{0}没有可用的种子（已为该种植盆单独选择）。");
```

`FarmRun.HasAutoReplant` 改成两个重载，现有单参数转给 `HasAutoReplant(book, null)`。

`IsAutoReplanted`：

```csharp
crops.HadCrop(pot.Id)
    && (book.PickFor(world.SaveKey, pot.Id) != null || book.PresetFor(world.SaveKey, pot)?.AutoReplant == true)
    && !(retryAt.TryGetValue(pot.Id, out var at) && now < at);
```

`PlantOne`：不要先 `if (preset == null) return NoPreset`。改为：

```csharp
var choice = Picks.ForPlanting(pot, kind, book, world, new Dictionary<int, int>());

if (choice == null)
{
    if (book.PickFor(world.SaveKey, pot.Id) != null) return new FarmOutcome.NoSeedFor(name, ""); // 见下
    if (book.PresetFor(world.SaveKey, pot) is not { } preset) return new FarmOutcome.NoPreset(name);

    return new FarmOutcome.NoSeedFor(name, preset.Name);
}
```

`NoSeedFor` 的第二个字段现在总是预设名，`FarmMessages` 用 `Texts.NoSeedFor`。更干净的做法：给 `FarmOutcome.NoSeedFor` 加 `bool IsPick`，或空 Preset 字符串表示 pick。

采用空 Preset 表示 pick：

```csharp
FarmOutcome.NoSeedFor noSeed => string.IsNullOrEmpty(noSeed.Preset)
    ? Texts.NoSeedForPick.Say(isChinese, noSeed.Pot)
    : Texts.NoSeedFor.Say(isChinese, noSeed.Pot, noSeed.Preset),
```

`PlantWhere`：

```csharp
var choice = Picks.ForPlanting(pot, kind, book, world, reserved);
```

删掉 `var preset = book.PresetFor(...)`。

`Fertilize` 循环内：

```csharp
var fertId = Picks.ForFertilizing(pot, kind, book, world, reserved);
```

`FarmSession.RunAuto`：

```csharp
if (world.Robots.Count == 0 && !FarmRun.HasAutoReplant(book, world.SaveKey)) return;
```

- [ ] **Step 4: 跑测试，确认通过**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~FarmRunTests|FullyQualifiedName~RefreshCostTests"`

Expected: PASS。`Auto_replant_leaves_pots_alone_when_their_preset_does_not_ask` 仍然空种（无 pick）。

- [ ] **Step 5: Commit**

```bash
git add src/FarmHub/Core/FarmRun.cs src/FarmHub/Core/Texts.cs src/FarmHub/Core/FarmMessages.cs src/FarmHub/Adapters/FarmSession.cs tests/FarmHub.Tests/FarmRunTests.cs
git commit -m "$(cat <<'EOF'
feat: plant, fertilize and auto-replant from a pot's own pick
EOF
)"
```

---

### Task 5: FarmView / HudView JSON

**Files:**
- Modify: `src/FarmHub/Core/FarmView.cs`
- Modify: `src/FarmHub/Core/HudView.cs`
- Test: `tests/FarmHub.Tests/FarmViewTests.cs`
- Test: `tests/FarmHub.Tests/HudViewTests.cs`（若已有 replant 测例则改调用；否则在 `FarmViewTests` 里断言 `Plan` 的 `next` 即可，HUD 的 `Replants` 用同一个 `ForPlanting`）

**Interfaces:**
- Consumes: `Picks.ForPlanting` / `ForFertilizing`、`PickFor`
- Produces: 每个 pot JSON 增加 `from: "pick"`、`ownSeed`、`ownFert`、`unsuitable`（植物 id 数组）；`from === "pick"` 时 `preset` 仍是房间/楼层/`all` 的 id（忽略单盆命名覆盖）

- [ ] **Step 1: 写失败测试**

`FarmViewTests.cs` 追加：

```csharp
[Fact]
public void A_picked_pot_names_its_seed_and_keeps_the_room_preset_id()
{
    var book = WheatBook().SetPick("slot-1", 1, new PotPick(TomatoSeed, Super));
    var game = new FakeGame { Stock = { [TomatoSeed] = 2, [WheatSeed] = 9, [Super] = 4 }, Pots = { P(1, unsuitable: Tomato), P(2) } };
    var one = Pot(View(game, book), 1);
    var two = Pot(View(game, book), 2);

    Assert.Equal("pick", one.GetProperty("from").GetString());
    Assert.Equal("p1", one.GetProperty("preset").GetString());
    Assert.Equal(TomatoSeed, one.GetProperty("ownSeed").GetInt32());
    Assert.Equal(Super, one.GetProperty("ownFert").GetInt32());
    Assert.Equal(Tomato, one.GetProperty("unsuitable")[0].GetInt32());
    Assert.False(one.TryGetProperty("next", out _));
    Assert.Equal(0, two.GetProperty("ownSeed").GetInt32());
    Assert.Equal("all", two.GetProperty("from").GetString());
    Assert.Equal(WheatSeed, two.GetProperty("next").GetProperty("seed").GetInt32());
}
```

现有 `A_pot_says_which_preset_it_follows_and_why` 必须继续通过（无 pick 时 `from` 仍是 `pot`/`room`/`floor`/`all`）。

- [ ] **Step 2: 跑测试，确认失败**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~FarmViewTests.A_picked_pot"`

Expected: 没有 `ownSeed` / `from` 不是 `pick`。

- [ ] **Step 3: 最小实现**

`FarmView.Plan` 循环内删掉 `PresetFor` + `Seed`/`Fertilizer`，改为：

```csharp
if (FarmRun.CanPlant(pot)) plant[pot.Id] = Picks.ForPlanting(pot, kind, book, world, reserved);
else if (FarmRun.CanFertilize(pot)) fertilize[pot.Id] = Picks.ForFertilizing(pot, kind, book, world, reserved);
```

`PresetOf` 改为返回房间级预设 + 来源：

```csharp
private static (FarmPreset? Preset, string From) PresetOf(PresetBook book, string? saveKey, Pot pot)
{
    if (book.PickFor(saveKey, pot.Id) != null) return (RoomPreset(book, pot), "pick");
    if (book.Find(book.OverrideFor(saveKey, pot.Id)) is { } own) return (own, "pot");

    foreach (var (use, from) in new[] { (PresetBook.AreaUse(pot.Area), "room"), (PresetBook.FloorUse(pot.Floor), "floor"), (PresetBook.AllUse, "all") })
    {
        if (book.Uses.TryGetValue(use, out var id) && book.Find(id) is { } preset) return (preset, from);
    }

    return (null, "");
}

private static FarmPreset? RoomPreset(PresetBook book, Pot pot) =>
    book.Find(book.Uses.TryGetValue(PresetBook.AreaUse(pot.Area), out var room) ? room : null)
    ?? book.Find(book.Uses.TryGetValue(PresetBook.FloorUse(pot.Floor), out var floor) ? floor : null)
    ?? book.Find(book.Uses.TryGetValue(PresetBook.AllUse, out var all) ? all : null);
```

`Find(null)` 已返回 null。更直接：复用 `Used` 逻辑。`Used` 是私有实例方法，可写成：

```csharp
book.PresetForFloor 不能用（它忽略房间）。按 Area → Floor → All 查 Uses，不要读 OverrideFor。
```

`WritePot` 在 `from` 之后：

```csharp
var pick = book.PickFor(world.SaveKey, pot.Id);

json.WriteNumber("ownSeed", pick?.SeedId ?? 0);
json.WriteNumber("ownFert", pick?.FertId ?? 0);
json.WriteStartArray("unsuitable");
foreach (var plantId in pot.Unsuitable.OrderBy(id => id)) json.WriteNumberValue(plantId);
json.WriteEndArray();
```

`HudView.Replants` 把 `PresetFor` + `Seed` 换成 `Picks.ForPlanting`（ripe 盆也能算下一种子，`FromPick`/`Seed` 不检查 `CanPlant`）。

- [ ] **Step 4: 跑测试，确认通过**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~FarmViewTests|FullyQualifiedName~HudViewTests"`

Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/FarmHub/Core/FarmView.cs src/FarmHub/Core/HudView.cs tests/FarmHub.Tests/FarmViewTests.cs tests/FarmHub.Tests/HudViewTests.cs
git commit -m "$(cat <<'EOF'
feat: show a pot's own seed pick in the window JSON
EOF
)"
```

---

### Task 6: 窗口「这个种植盆」改成选种子/肥料

**Files:**
- Modify: `src/FarmHub/page.js`
- Modify: `src/FarmHub/Core/Texts.cs`（`noSaveYet`、`cannotGrow`、`plantNoteOwn`）
- Test: `tests/FarmHub.Tests/PageScriptTests.cs`
- Test: `tests/FarmHub.Tests/TextsTests.cs`（改 `noSaveYet` 英文时，ENGLISH 必须同步）

**Interfaces:**
- Consumes: pot JSON 的 `from`/`ownSeed`/`ownFert`/`unsuitable`/`preset`
- Produces: 命令 `potpick|{id}|{seed}|{fert}`；`from === 'pick'` 时显示肥料芯片

- [ ] **Step 1: 写失败测试**

改 `PageScriptTests.cs`：

把 `A_pot_takes_a_preset_of_its_own_from_its_detail` 换成：

```csharp
[Fact]
public void A_pot_takes_a_seed_of_its_own_from_its_detail()
{
    var page = Opened();

    page.Click("panelButton('pick','1')");
    page.Click("panelButton('potseed','200')");

    Assert.Equal(new PageCommand[] { new PageCommand.PickPot(1, WheatSeed, 0) }, page.Sent);
}

[Fact]
public void A_picked_pot_can_set_fertilizer_and_return_to_the_room_preset()
{
    var game = Home();
    var book = TwoPresets().SetPick("slot-1", 1, new PotPick(WheatSeed, 0));
    var page = Opened(game, book);

    page.Click("panelButton('pick','1')");

    Assert.True(page.Is("panelButton('potfert','300')"));
    Assert.False(page.Is("panelButton('assign','p2|1')"));

    page.Click("panelButton('potfert','300')");
    page.Click("panelButton('potclear')");

    Assert.Equal(new PageCommand[] { new PageCommand.PickPot(1, WheatSeed, Basic), new PageCommand.PickPot(1, 0, 0) }, page.Sent);
}

[Fact]
public void Following_the_room_preset_hides_the_fertilizer_chips()
{
    var page = Opened();

    page.Click("panelButton('pick','1')");

    Assert.True(page.Is("!panelButton('potfert','300')"));
    Assert.True(page.Is("panelButton('potclear').disabled === false"));
}

[Fact]
public void In_a_game_never_saved_a_pot_seed_cannot_be_picked()
{
    var game = Home();
    game.SaveKey = null;

    var page = Opened(game);

    page.Click("panelButton('pick','1')");
    page.Click("panelButton('potseed','200')");

    Assert.True(page.Is("panelButton('potseed','200').disabled"));
    Assert.Empty(page.Sent);
}
```

删除或改写旧的 `In_a_game_never_saved_presets_cannot_be_picked_per_pot`（它点 `assign`）。`assign` 的解析测试留在 `PageCommandTests`。

`Following_the_room_preset_hides_the_fertilizer_chips` 里 `panelButton('potfert','300')` 不存在时，FakePage 的 `panelButton` 返回 `undefined`，`page.Is("!panelButton('potfert','300')")` 为 true。`potclear` 在跟房间走时仍显示（选中的「房间或楼层预设」芯片），不要 disabled。

- [ ] **Step 2: 跑测试，确认失败**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PageScriptTests.A_pot_takes_a_seed"`

Expected: 没有 `potseed` 按钮。

- [ ] **Step 3: 最小实现**

`Texts.Page` 与 `ENGLISH` 同步修改/新增：

```
noSaveYet: "Save the game once to pick a seed per pot." / "保存一次游戏后即可为每个种植盆选择种子和肥料。"
cannotGrow: "This pot cannot grow it" / "这个种植盆种不了"
plantNoteOwn: "This pot plants this seed after harvest." / "这个种植盆收获后按这种子补种。"
```

`FROM_WORD` 增加 `pick: 'fromPot'`。

`state` 增加 `potPickSearch: ''`。

`LOCAL` 增加：

```javascript
potseed: function (v) { sendPotPick(+v, currentPot().ownSeed ? (currentPot().ownFert || 0) : 0); },
potfert: function (v) { sendPotPick(currentPot().ownSeed, +v); },
potclear: function () { sendPotPick(0, 0); }
```

```javascript
function currentPot() {
  return find(pots(), function (p) { return String(p.id) === String(state.sel); }) || {};
}

function sendPotPick(seed, fert) {
  if (!state.data.saved) return;
  sendAction('potpick|' + state.sel + '|' + seed + '|' + fert);
}
```

把 `presetPick` 整段换成规格里的 UI：

- 来源行：`from === 'pick'` 时标题为 `cropOfSeed(pot.ownSeed).name + ' · ' + (ownFert ? fertOf(ownFert).name : say('noFert'))`，副标题 `fromPot`；否则仍是预设名 + `FROM_WORD[from]`。
- 芯片：`potclear` 无 args，选中条件 `from !== 'pick'`。
- 种子：`cat.seedList` 中 `perPot(s.id, kind.cap) > 0` 且（`owned > 0` 或 `s.id === pot.ownSeed`），按拥有数量排序。超过 `MAX_ADD` 时用 `picker('potpicksearch', state.potPickSearch, 'potpicklist')`，过滤逻辑与 `fillSeedAdd` 相同（无搜索只显示拥有的；有搜索按名字）。芯片 `potseed`，args 为种子 id。
- `from === 'pick'` 时再画肥料行：`noFert` + `cat.fertList`，动作为 `potfert`。
- 未存档：所有 `[data-act]` disabled，显示 `noSaveYet`。

`onInput`：`field === 'potpicksearch'` 时设 `state.potPickSearch` 并 `render()`（或只重画详情）。点开另一个盆时把 `potPickSearch` 清掉。

`nextPlantingList`：若 `pot.from === 'pick'`，只画 `ownSeed` 一行：太大用 `tooBig`，`unsuitable` 含该作物的 `plant` 用 `cannotGrow`，数量不够用红色 `nSeeds`；有 `pot.next` 则标 `nextBadge`。下面用 `plantNoteOwn`，不要用预设的 keep 说明。无 `ownSeed` 时显示 `nextNone`。

房间标题 `groupHead` 不用改：Task 5 已让 `preset` 在 `from === 'pick'` 时仍是房间级 id。

- [ ] **Step 4: 跑测试，确认通过**

Run: `dotnet test tests/FarmHub.Tests --filter "FullyQualifiedName~PageScriptTests|FullyQualifiedName~TextsTests"`

Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/FarmHub/page.js src/FarmHub/Core/Texts.cs tests/FarmHub.Tests/PageScriptTests.cs
git commit -m "$(cat <<'EOF'
feat: pick a pot's seed and fertilizer from its detail
EOF
)"
```

---

### Task 7: 说明、changelog、版本号

**Files:**
- Modify: `src/FarmHub/Plugin.cs`（`Version = "0.5.18"`）
- Modify: `CHANGELOG.md`
- Modify: `README.md`（Features 里 Per pot 那条）
- Modify: `STEAM.md` / `NEXUS.md` 对应中文条目

**Interfaces:** 无代码接口。

- [ ] **Step 1: 改文档（本任务无失败测试；改完跑全量测试）**

`CHANGELOG.md` 顶部：

```markdown
## 0.5.18

- Made for Survival Log 1.2.24510. Needs Exiled's Toolkit 0.38.0 or newer.
- A pot's detail can pick one seed and one fertilizer for that pot alone. Harvest replants it. Light or heat that cannot grow the crop leaves the pot empty.
```

`README.md` 把 **Per pot, room or floor** 改成：预设仍按全部/楼层/房间；单个盆可以在详情里直接选一种子和一种肥料，完全独立。旧的「给盆绑一套预设」若已写在 `farm-hub.json` 里继续有效。

`STEAM.md` / `NEXUS.md` 把「任何种植盆也可以单独指定预设」改成「点开种植盆可直接选种子和肥料，只对这个盆生效」。

- [ ] **Step 2: 全量测试**

Run: `dotnet test tests/FarmHub.Tests`

Expected: 全部 PASS。

- [ ] **Step 3: Commit**

```bash
git add src/FarmHub/Plugin.cs CHANGELOG.md README.md STEAM.md NEXUS.md
git commit -m "$(cat <<'EOF'
docs: note per-pot seed and fertilizer picks in 0.5.18
EOF
)"
```

---

## 自检（对照规格）

| 规格条目 | 任务 |
|----------|------|
| JSON `picks`、旧文件、坏 seed 丢掉 | Task 1 |
| pick 优先于覆盖/房间/楼层/all；写入清覆盖；seed=0 全清 | Task 1 |
| 无存档拒绝 | Task 2 |
| `potpick` 解析 / 畸形忽略 | Task 2 |
| ForPlanting / ForFertilizing 规则 | Task 3 |
| Plant / Auto / 门闩 / 失败文案 | Task 4 |
| View `from`/`ownSeed`/`ownFert`、房间标题用房间预设 | Task 5 |
| 详情芯片、未存档 disabled、跟房间走无肥料行、下次种植 | Task 6 |
| README / Steam / Nexus / changelog | Task 7 |
| 机器人不读 pick | 不改 `PresetForFloor` / `RobotFills` |
| 保留 `assign` | Task 6 只停发，Task 2 不删解析 |
