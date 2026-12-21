using System.Globalization;

namespace FarmHub.Core;

/// <summary>What a preset command did: the book to keep (null when nothing changed) and the line for the status bar.</summary>
public sealed record BookEdit(PresetBook? Book, string Message);

/// <summary>The window's preset and assignment commands, applied to the book. Saving it is the caller's job.</summary>
public static class BookEdits
{
    public static BookEdit SavePreset(PresetBook book, string json, bool isChinese)
    {
        var edit = PresetJson.ReadEdit(json, Texts.NewPresetName.Pick(isChinese));

        if (edit == null) return new BookEdit(null, Texts.PresetBad.Pick(isChinese));

        return new BookEdit(book.Save(edit.Preset, edit.Uses), Texts.PresetSaved.Say(isChinese, edit.Preset.Name));
    }

    public static BookEdit DeletePreset(PresetBook book, string presetId, bool isChinese)
    {
        var preset = book.Find(presetId);

        return preset == null ? new BookEdit(null, Texts.PresetBad.Pick(isChinese)) : new BookEdit(book.Delete(presetId), Texts.PresetDeleted.Say(isChinese, preset.Name));
    }

    /// <summary>A pot's own preset is kept per save, so a game never saved has nowhere to keep it.</summary>
    public static BookEdit Assign(PresetBook book, string? saveKey, PageCommand.Assign assign, bool isChinese)
    {
        if (saveKey == null) return new BookEdit(null, Texts.NoSave.Pick(isChinese));

        if (assign.PresetId.Length == 0) return new BookEdit(book.Assign(saveKey, assign.PotIds, ""), Texts.AssignedDefault.Say(isChinese, assign.PotIds.Count));

        var preset = book.Find(assign.PresetId);

        return preset == null
            ? new BookEdit(null, Texts.PresetBad.Pick(isChinese))
            : new BookEdit(book.Assign(saveKey, assign.PotIds, preset.Id), Texts.AssignedOwn.Say(isChinese, assign.PotIds.Count, preset.Name));
    }

    /// <summary>给一个种植盆记下种子和肥料。无存档时不改书；SeedId 为 0 表示改回房间或楼层预设。</summary>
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
}
