using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Refii.Bnk;
using Refii.Core;
using Refii.Gdb;
using Refii.Text;

namespace Refii.Titles.Fable2;

public static class Engine_MorphMirrorQuest
{
    public const string QuestName = "RefiiMurgosMirror";
    public const string DefinitionName = "Quest_" + QuestName;
    public const string NameTag = "TEXT_QUEST_REFII_MURGOS_MIRROR_NAME";
    public const string DescriptionTag = "TEXT_QUEST_REFII_MURGOS_MIRROR_DESCRIPTION";
    public const string ObjectiveTag = "TEXT_QUEST_REFII_MURGOS_MIRROR_OBJECTIVE";
    public const int RewardGold = 100;
    public const int TrailMargin = 1;
    public static readonly uint Definition = Engine_GameHash.Fnv1(DefinitionName);
    public const string ScreenImageName = "albion_Epilogue_Screen_Image";
    public const string ScreenImagePath = @"art\GUI\questscreenshots\albion_Epilogue_Screen_Image.tex";
    public static readonly uint ScreenImage = Engine_GameHash.Fnv1(ScreenImageName);

    /// <summary>Each tag's own-words key; each language's book gets the line in its own language.</summary>
    public static readonly IReadOnlyList<(string Tag, string Key)> Text = new[]
    {
        (NameTag, "REFII_F2_MIRROR_NAME"),
        (DescriptionTag, "REFII_F2_MIRROR_QUEST_DESCRIPTION"),
        (ObjectiveTag, "REFII_F2_MIRROR_QUEST_OBJECTIVE"),
    };

    private const uint SideQuestType = 1;
    private const uint JobType = 5;

    private static readonly string[] OtherRewards =
    {
        "RewardRenown", "RewardExperience", "RewardStrengthExperience", "RewardSkillExperience", "RewardWillExperience",
    };

    private static readonly uint RewardMoneyField = Engine_GameHash.Fnv1("RewardMoney");
    private static readonly uint PriorityField = Engine_GameHash.Fnv1("DisplayPriority");
    private static readonly uint TypeField = Engine_GameHash.Fnv1("Type");
    private static readonly uint ScreenShotField = Engine_GameHash.Fnv1("ScreenShot");

    public static bool AddDefinition(GdbPatchDatabase patch, GdbMulti multi)
    {
        if (!TryFindTemplate(multi, out GdbCursor template, out byte flags)) return false;
        var entry = new GdbPatchEntry(Definition, flags);
        foreach (var field in multi.InheritedFields(template))
        {
            entry.Properties.Add(new GdbPatchProperty(field.Hash, field.Type, field.Raw));
            if (field.Type == GdbFieldType.String && multi.NameOf(field.Raw) is { Length: > 0 } text)
                patch.Names[field.Raw] = text;
        }
        void Set(string name, GdbFieldType type, uint value)
        {
            uint hash = Engine_GameHash.Fnv1(name);
            entry.Properties.RemoveAll(property => property.NameHash == hash);
            entry.Properties.Add(new GdbPatchProperty(hash, type, value));
            patch.Names[hash] = name;
        }
        void SetTag(string name, string tag)
        {
            uint hash = Engine_GameHash.Fnv1(tag);
            patch.Names[hash] = tag;
            Set(name, GdbFieldType.String, hash);
        }
        void SetNumber(string name, uint value)
        {
            uint hash = Engine_GameHash.Fnv1(name);
            GdbPatchProperty? stated = entry.Properties.FirstOrDefault(property => property.NameHash == hash);
            Set(name, stated is { Type: GdbFieldType.Enum } ? GdbFieldType.Enum : GdbFieldType.Int, value);
        }
        SetTag("NameTag", NameTag);
        SetTag("DescriptionTag", DescriptionTag);
        SetTag("FirstObjectiveTag", ObjectiveTag);
        SetNumber("Type", SideQuestType);
        SetNumber("RewardMoney", RewardGold);
        foreach (string reward in OtherRewards)
        {
            uint hash = Engine_GameHash.Fnv1(reward);
            if (entry.Properties.Any(property => property.NameHash == hash)) SetNumber(reward, 0);
        }
        entry.Properties.RemoveAll(property => property.NameHash == Engine_GameHash.Fnv1("RewardItems"));
        patch.Entries.RemoveAll(existing => existing.Id == Definition);
        patch.Entries.Add(entry);
        patch.Names[Definition] = DefinitionName;
        if (!patch.Aliases.Contains((Definition, Definition))) patch.Aliases.Add((Definition, Definition));
        AddScreenImage(patch, multi);
        return true;
    }

    /// <summary>
    /// The save card picture is <c>&lt;prefix&gt;_Epilogue_Screen_Image</c>.ScreenShot for the saved quest name
    /// (TU1 sub_824714E8, disc sub_8283D088); a name with no quest prefix, ours included, asks for "albion", and
    /// a missing record leaves the card blank. States that record with the picture an empty-name card hashes,
    /// shaped like a shipped screen image record; a shipped record that already states a picture is kept.
    /// </summary>
    public static bool AddScreenImage(GdbPatchDatabase patch, GdbMulti multi)
    {
        uint picture = Engine_GameHash.ResourcePath(ScreenImagePath);
        bool Stated(uint raw) => raw != 0 && raw != GdbHash.Null;
        uint id = ScreenImage;
        GdbCursor template = default;
        if (multi.TryLookup(ScreenImage, out GdbCursor shipped))
        {
            if (multi.TryFindInherited(shipped, ScreenShotField, (int)GdbFieldType.String, out _, out uint raw, out _) && Stated(raw))
                return true;
            id = shipped.View.RecordHash(shipped.Record);
            template = shipped;
        }
        else
        {
            uint best = uint.MaxValue;
            foreach (GdbView view in multi.Views)
            {
                for (int index = 0; index < view.RecordCount; index++)
                {
                    uint hash = view.RecordHash(index);
                    if (hash >= best || !view.TryFindLocalRaw(index, ScreenShotField, (int)GdbFieldType.String, out uint raw, out _) || !Stated(raw))
                        continue;
                    best = hash;
                    template = new GdbCursor(view, index);
                }
            }
            if (!template.Valid) return false;
        }
        var entry = new GdbPatchEntry(id, template.View.RecordSchemaFlags(template.Record));
        foreach (var field in multi.InheritedFields(template))
            if (field.Hash != ScreenShotField) entry.Properties.Add(new GdbPatchProperty(field.Hash, field.Type, field.Raw));
        entry.Properties.Add(new GdbPatchProperty(ScreenShotField, GdbFieldType.String, picture));
        patch.Names[ScreenShotField] = "ScreenShot";
        patch.Entries.RemoveAll(existing => existing.Id == id);
        patch.Entries.Add(entry);
        if (id == ScreenImage)
        {
            patch.Names[ScreenImage] = ScreenImageName;
            if (!patch.Aliases.Contains((ScreenImage, ScreenImage))) patch.Aliases.Add((ScreenImage, ScreenImage));
        }
        return true;
    }

    public static bool TryFindTemplate(GdbMulti multi, out GdbCursor template, out byte flags)
    {
        template = default;
        flags = 0;
        var definitions = new Dictionary<uint, GdbCursor>();
        foreach (GdbView view in multi.Views)
        {
            for (int index = 0; index < view.RecordCount; index++)
            {
                uint hash = view.RecordHash(index);
                if (definitions.ContainsKey(hash) || !multi.TryLookup(hash, out GdbCursor cursor)) continue;
                if (TryNumber(multi, cursor, RewardMoneyField, out _) && TryNumber(multi, cursor, PriorityField, out _))
                    definitions[hash] = cursor;
            }
        }
        if (definitions.Count == 0) return false;

        uint ParentOf(GdbCursor cursor) =>
            cursor.View.TryFindLocalRaw(cursor.Record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _) ? parent : 0;
        var parents = new HashSet<uint>();
        var rootOf = new Dictionary<uint, uint>();
        foreach ((uint hash, GdbCursor cursor) in definitions)
        {
            uint root = hash;
            GdbCursor at = cursor;
            for (int depth = 0; depth < 64; depth++)
            {
                uint parent = ParentOf(at);
                if (!definitions.TryGetValue(parent, out GdbCursor next)) break;
                if (depth == 0) parents.Add(parent);
                root = parent;
                at = next;
            }
            rootOf[hash] = root;
        }
        bool IsJob(uint hash) => TryNumber(multi, definitions[hash], TypeField, out uint type) && type == JobType;
        uint best = rootOf.Values.Distinct()
            .OrderBy(IsJob)
            .ThenByDescending(root => rootOf.Values.Count(value => value == root))
            .ThenBy(root => root)
            .First();
        template = definitions[best];
        uint leaf = rootOf.Where(pair => pair.Value == best && pair.Key != best && !parents.Contains(pair.Key) && !IsJob(pair.Key))
            .Select(pair => pair.Key).DefaultIfEmpty(best).Min();
        GdbCursor shaped = definitions[leaf];
        flags = shaped.View.RecordSchemaFlags(shaped.Record);
        return true;
    }

    private static bool TryNumber(GdbMulti multi, GdbCursor cursor, uint field, out uint value) =>
        multi.TryFindInherited(cursor, field, (int)GdbFieldType.Int, out _, out value, out _) ||
        multi.TryFindInherited(cursor, field, (int)GdbFieldType.Enum, out _, out value, out _);

    private const int CacheFormat = 2;

    public static void AttachText(BnkFileSystem mounted)
    {
        bool changed = false;
        foreach (string language in new List<string>(mounted.EnumerateDirectories("language")))
        {
            string table = $"language/{language}/text/book.babel";
            if (!mounted.TryGetFile(table, out BnkFile file)) continue;
            try
            {
                byte[] original = file.ReadAllBytes();
                byte[] key = Engine_KeyedFileCache.Key(CacheFormat, typeof(Engine_MorphMirrorQuest), new[] { original });
                string cache = System.IO.Path.Combine(Engine_Title.Fable2.CacheDirectory, "mirror-quest-text", language + ".bin");
                if (!Engine_KeyedFileCache.TryRead(cache, key, out byte[] bytes))
                {
                    BabelOverlayResult result = BabelOverlay.Apply(original, Rows(language));
                    foreach (string error in result.Errors) GD.PushWarning($"[morph-mirror] quest text: {table}: {error}");
                    if (result.Applied == 0) continue;
                    bytes = result.Bytes;
                    Engine_KeyedFileCache.Write(cache, key, bytes);
                }
                byte[] served = bytes;
                mounted.AddVirtualFile(table, $"<refii-mirror-quest:{table}>", served.LongLength, () => served, "Refii");
                changed = true;
            }
            catch (Exception exception)
            {
                GD.PushWarning($"[morph-mirror] quest text: '{table}' could not be written: {exception.Message}");
            }
        }
        if (changed) Engine_BnkTextBankLoader.Invalidate();
    }

    /// <summary>The rows for one language folder's book (en-uk when none is named).</summary>
    public static List<BabelOverlayRow> Rows(string? language = null)
    {
        string culture = Engine_OwnWords.CultureOf(language);
        return Text.Select(text => new BabelOverlayRow
        {
            Key = text.Tag,
            Value = Engine_OwnWords.Fable2.Get(text.Key, culture) ?? Engine_OwnWords.Fable2.Get(text.Key, Engine_GameCulture.Fallback) ?? text.Key,
            Mod = "Refii",
        }).ToList();
    }
}
