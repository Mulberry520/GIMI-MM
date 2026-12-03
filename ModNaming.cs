using System.IO;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ModManager;

internal sealed record NamedMod(string Category, CatalogObject? Object, string? Prefix = null);

internal sealed record ModLabel(NamedMod Named, string Text)
{
    public string Subject => Named.Object?.Label ?? ModNaming.CategoryLabel(Named.Category);
    public string Description => Text.Length > 0 ? Text : TextFor("NoDescription");
    public string DescriptionWithSpace => " " + Description;
    public string FullName => Subject + DescriptionWithSpace;

    public bool Matches(string query) =>
        Description.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Subject.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Named.Object?.MatchesName(query) == true
        || (query.Contains(' ') && FullName.Contains(query, StringComparison.OrdinalIgnoreCase));
}

internal sealed record ModCategoryOption(
    string Category,
    string Label,
    string Prefix,
    string Context,
    CatalogObject? Object
)
{
    public bool Matches(string query) =>
        Label.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Context.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Prefix.Contains(query, StringComparison.OrdinalIgnoreCase)
        || ModNaming.ChineseCategoryLabel(Category).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Object?.MatchesName(query) == true;
}

internal static class ModNaming
{
    public const int MaxDescriptionLength = 100;

    private static readonly Dictionary<string, string?> CategoriesByPrefix = ClassificationResources.Categories
        .Where(category => category.UsesNamePrefix)
        .SelectMany(category => (category.PrefixAliases ?? []).Where(IsNamePrefix).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(prefix => (Prefix: prefix, category.Id)))
        .GroupBy(item => item.Prefix, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Count() == 1 ? group.First().Id : null,
            StringComparer.OrdinalIgnoreCase);

    private static readonly ILookup<string, CatalogObject> ObjectsByPrefix = IndexObjectPrefixes(name => name);
    private static readonly ILookup<string, CatalogObject> ObjectsByNormalizedPrefix = IndexObjectPrefixes(NormalizePrefix);
    private static readonly Dictionary<string, CatalogCategory> CategoryIds = ClassificationResources.Categories
        .Where(category => category.UsesNamePrefix).ToDictionary(category => category.Id, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, CatalogObject> ObjectIds = ClassificationResources.Objects.Values
        .ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);

    private static ILookup<string, CatalogObject> IndexObjectPrefixes(Func<string, string> key) =>
        ClassificationResources.Objects.Values
            .SelectMany(item => item.Names.Keys.Select(item.LocalizedName).Concat(item.Aliases ?? []).Append(item.Id)
                .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Contains('_')).Select(key)
                .Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => (Name: name, Object: item)))
            .ToLookup(pair => pair.Name, pair => pair.Object, StringComparer.OrdinalIgnoreCase);

    private static string NormalizePrefix(string name)
    {
        var normalized = new StringBuilder();
        foreach (var rune in name.Normalize(NormalizationForm.FormD).EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune))
                normalized.Append(rune);
        return normalized.ToString();
    }

    public static IReadOnlyList<ModCategoryOption> CreateOptions() =>
        ClassificationResources.Categories.Where(category => category.UsesNamePrefix)
            .Select(category => new ModCategoryOption(category.Id, category.Label, category.Id,
                string.Join(" / ", category.Names.Values.Distinct(StringComparer.OrdinalIgnoreCase)), null))
            .Concat(ClassificationResources.Objects.Values.OrderBy(item => item.Kind == "weapon")
                .ThenBy(item => item.Label).Select(CreateObjectOption))
            .Prepend(new ModCategoryOption(ClassificationResources.UnclassifiedCategory,
                CategoryLabel(ClassificationResources.UnclassifiedCategory), "", "", null))
            .ToArray();

    public static string CategoryLabel(string category) => ClassificationResources.Category(category).Label;

    public static string ChineseCategoryLabel(string category) =>
        ClassificationResources.Category(category).LocalizedName(Chinese);

    private static ModCategoryOption CreateObjectOption(CatalogObject item) =>
        new(item.Kind, item.Label, item.Id,
            $"{CategoryLabel(item.Kind)} · {item.LocalizedName(LanguageCode == English ? Chinese : English)}", item);

    private static bool IsNamePrefix(string name) =>
        !name.Contains('_') && !IsDisabled(name) && ModWorkspace.IsSafeName(name);

    private static string DefaultPrefix(ModCategoryOption option)
    {
        if (option.Category == ClassificationResources.UnclassifiedCategory)
            return "";

        var id = option.Object?.Id ?? option.Category;
        if (IsNamePrefix(id) && Classify(id + "_") is { } named
            && named.Category == option.Category && named.Object?.Id == option.Object?.Id)
            return id;

        throw new InvalidOperationException(TextFor(option.Object is null
            ? "ThisCategoryHasNoValidFolderPrefix" : "ThisObjectHasNoValidFolderPrefix"));
    }

    public static string Description(string name)
    {
        var bare = BareName(name);
        var separator = bare.IndexOf('_');
        return separator < 0 ? bare : bare[(separator + 1)..];
    }

    public static string LimitDescription(string description, int limit = MaxDescriptionLength)
    {
        if (description.Length <= limit)
            return description;
        if (limit > 0 && char.IsHighSurrogate(description[limit - 1]))
            limit--;
        return description[..limit];
    }

    public static string LimitDescriptionInput(string description, int limit = MaxDescriptionLength)
    {
        var characters = StringInfo.ParseCombiningCharacters(description);
        return characters.Length > limit ? description[..characters[limit]] : description;
    }

    public static int DescriptionLength(string description) => new StringInfo(description).LengthInTextElements;

    public static string NormalizeDescription(string description, int limit = MaxDescriptionLength)
    {
        var clean = new StringBuilder();
        var separator = false;
        foreach (var character in description.EnumerateRunes())
        {
            if (Rune.IsLetter(character) || Rune.IsNumber(character))
            {
                if (separator && clean.Length > 0)
                    clean.Append('_');
                clean.Append(character);
                separator = false;
            }
            else if (!separator && clean.Length > 0 && Rune.GetUnicodeCategory(character) is
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                clean.Append(character);
            else
                separator = true;
        }
        return LimitDescriptionInput(clean.ToString(), limit).TrimEnd('_');
    }

    public static string RandomSuffix() => RandomNumberGenerator.GetHexString(8, lowercase: true);

    public static string NameForInfo(string currentName, ModCategoryOption option, string description, string? suffix = null)
    {
        var prefix = DefaultPrefix(option);
        var limit = 255 - ModWorkspace.DisabledPrefix.Length - prefix.Length - 1;
        var reserved = suffix is null ? 0 : suffix.Length + 1;
        if (limit <= reserved)
            throw new InvalidOperationException(TextFor("TheNewFolderNameIsTooLong"));

        var clean = LimitDescription(NormalizeDescription(description, MaxDescriptionLength - reserved), limit - reserved).TrimEnd('_');
        if (suffix is not null)
            clean = clean.Length == 0 ? suffix : $"{clean}_{suffix}";
        var candidate = $"{prefix}_{clean}";
        return IsDisabled(currentName) ? ModWorkspace.DisabledPrefix + candidate : candidate;
    }

    public static NamedMod Classify(string name)
    {
        var separator = name.IndexOf('_');
        if (separator <= 0)
            return new(ClassificationResources.UnclassifiedCategory, null);

        var prefix = name[..separator];
        if (CategoryIds.TryGetValue(prefix, out var categoryId))
            return new(categoryId.Id, null, prefix);
        if (ObjectIds.TryGetValue(prefix, out var objectId))
            return new(objectId.Kind, objectId, prefix);
        if (CategoriesByPrefix.TryGetValue(prefix, out var category))
            return category is not null ? new(category, null, prefix) : new(ClassificationResources.UnclassifiedCategory, null);

        var match = ObjectsByPrefix[prefix].ToArray();
        if (match.Length == 0)
            match = ObjectsByNormalizedPrefix[NormalizePrefix(prefix)].ToArray();
        return match is [var target]
            ? new(target.Kind, target, prefix)
            : new(ClassificationResources.UnclassifiedCategory, null);
    }

    public static ModLabel ForDisplay(string name, NamedMod? named = null)
    {
        var bare = BareName(name);
        named ??= Classify(bare);
        var description = named.Prefix is { } prefix ? bare[(prefix.Length + 1)..] : bare;
        if (named.Prefix is null && !bare.StartsWith('_'))
        {
            // Recognize older hyphen-delimited labels for display without changing how folders are classified.
            var end = bare.IndexOf('_');
            if (end < 0)
                end = bare.Length;
            while (end > 0)
            {
                var separator = bare.LastIndexOf('-', end - 1);
                if (separator <= 0)
                    break;
                var candidate = Classify(bare[..separator] + "_");
                if (candidate.Prefix is not null)
                    return new(candidate, DisplayDescription(bare[(separator + 1)..]));
                end = separator;
            }
        }
        return new(named, DisplayDescription(description));
    }

    private static string DisplayDescription(string description) => description.Replace('_', ' ').Trim();

    public static string BareName(string name) =>
        IsDisabled(name) ? name[ModWorkspace.DisabledPrefix.Length..] : name;

    public static bool IsDisabled(string name) =>
        name.StartsWith(ModWorkspace.DisabledPrefix, StringComparison.OrdinalIgnoreCase);
}
