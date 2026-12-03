using System.IO;
using System.Text.Json;

namespace ModManager;

internal sealed record CatalogObject(
    string Id, string Kind, Dictionary<string, string> Names,
    string[]? Aliases, string? OwnerId, Dictionary<string, JsonElement> Facets)
{
    public string Label => LocalizedName(LanguageCode);
    public bool MatchesName(string query)
    {
        foreach (var name in ClassificationResources.SearchNames[Id])
            if (name.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public string LocalizedName(string language)
    {
        var name = Names.GetValueOrDefault(language, Names["en"]);
        return OwnerId is null ? name : $"{ClassificationResources.Owner(this).LocalizedName(language)}-{name}";
    }

    public string? GetFacet(string key)
    {
        var definition = ClassificationResources.Facet(key);
        var source = this;
        if (definition.OwnerFacet is not null)
        {
            if (OwnerId is null)
                return null;
            source = ClassificationResources.Owner(this);
        }

        var field = definition.OwnerFacet ?? key;
        if (!source.Facets.TryGetValue(field, out var value) && definition.InheritFromOwner && source.OwnerId is not null)
            ClassificationResources.Owner(source).Facets.TryGetValue(field, out value);
        return value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null
            : ClassificationResources.NormalizeFacetValue(key, value.ToString());
    }
}

internal sealed record CatalogCategory(string Id, Dictionary<string, string> Names, bool IsObjectCategory,
    string[]? Facets, string? ArtFolder, string[]? PrefixAliases)
{
    public string Label => LocalizedName(LanguageCode);

    public string LocalizedName(string language) =>
        Names.GetValueOrDefault(language) ?? Names.GetValueOrDefault(English) ?? Names.Values.FirstOrDefault() ?? Id;

    public bool UsesNamePrefix => !IsObjectCategory
        && Id is not (ClassificationResources.AllCategory or ClassificationResources.UnclassifiedCategory);
}

internal sealed record CatalogFacet(string[]? Values, string? OwnerFacet, bool InheritFromOwner);

internal static class ClassificationResources
{
    public const string AllCategory = "";
    public const string UnclassifiedCategory = "unclassified";

    // Keep the fallback separate from every displayable facet value.
    private const string UnlistedFacetValue = "\0";

    private sealed record CatalogData(CatalogObject[] Objects);
    private sealed record TaxonomyData(string DefaultCategory, CatalogCategory[] Categories,
        Dictionary<string, CatalogFacet> Facets, TaxonomyLabels Labels);
    private sealed record TaxonomyLabels(Dictionary<string, Dictionary<string, string>> Facets,
        Dictionary<string, Dictionary<string, Dictionary<string, string>>> CategoryFacets,
        Dictionary<string, Dictionary<string, Dictionary<string, string>>> Values,
        Dictionary<string, string> Other);

    private static readonly TaxonomyData Taxonomy = Read<TaxonomyData>("Classification");
    private static readonly Dictionary<string, CatalogCategory> CategoriesById = Taxonomy.Categories.ToDictionary(item => item.Id);
    public static IReadOnlyList<CatalogCategory> Categories => Taxonomy.Categories;
    public static string DefaultCategory => Taxonomy.DefaultCategory;
    public static CatalogCategory Category(string id) => CategoriesById[id];
    public static CatalogFacet Facet(string id) => Taxonomy.Facets[id];

    private static readonly CatalogData Catalog = LoadCatalog();
    public static IReadOnlyDictionary<string, CatalogObject> Objects { get; } = Catalog.Objects.ToDictionary(item => item.Id);
    internal static IReadOnlyDictionary<string, string[]> SearchNames { get; } = Catalog.Objects.ToDictionary(item => item.Id,
        item => item.Names.Values.Concat(item.Names.Keys.Select(item.LocalizedName)).Concat(item.Aliases ?? [])
            .Append(item.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    private static CatalogData LoadCatalog()
    {
        var catalog = Read<CatalogData>("ObjectCatalog");
        foreach (var item in catalog.Objects)
            if (CategoriesById.GetValueOrDefault(item.Kind)?.IsObjectCategory != true)
                throw new InvalidDataException($"Object '{item.Id}' refers to unknown object category '{item.Kind}' in Classification.json.");
        return catalog;
    }

    public static string FacetLabel(string facet, string? kind = null)
    {
        var custom = kind is null ? null : Taxonomy.Labels.CategoryFacets.GetValueOrDefault(kind)?.GetValueOrDefault(facet);
        return LocalizedLabel(custom ?? Taxonomy.Labels.Facets.GetValueOrDefault(facet), LanguageCode, facet);
    }

    private static string LocalizedLabel(Dictionary<string, string>? label, string language, string fallback) =>
        label?.GetValueOrDefault(language) ?? label?.GetValueOrDefault(English) ?? fallback;

    private static string ValueFacet(string facet) => Facet(facet).OwnerFacet ?? facet;
    private static string[] Values(string facet) => Facet(ValueFacet(facet)).Values ?? [];

    public static string? NormalizeFacetValue(string facet, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return Values(facet).Contains(value, StringComparer.Ordinal) ? value : UnlistedFacetValue;
    }

    public static IEnumerable<string> FacetChoices(string facet, IReadOnlySet<string> values)
    {
        foreach (var choice in Values(facet))
            if (choice != UnlistedFacetValue && values.Contains(choice))
                yield return choice;

        if (values.Contains(UnlistedFacetValue))
            yield return UnlistedFacetValue;
    }

    public static CatalogObject Owner(CatalogObject item) =>
        item.OwnerId is { } owner ? Objects[owner] : item;

    public static string? LegacyObjectLabel(string id) =>
        Objects.TryGetValue(id, out var item)
            ? Owner(item).Label : null;

    public static string ValueLabel(string facet, string value) =>
        value == UnlistedFacetValue ? LocalizedLabel(Taxonomy.Labels.Other, LanguageCode, "Other")
            : LocalizedLabel(Taxonomy.Labels.Values.GetValueOrDefault(ValueFacet(facet))?.GetValueOrDefault(value), LanguageCode, value);

    public static T Read<T>(string name)
    {
        using var stream = typeof(ClassificationResources).Assembly.GetManifestResourceStream($"ModManager.{name}.json")
            ?? throw new InvalidDataException(FormatText("ClassificationResourceIsMissing", name));
        return JsonSerializer.Deserialize<T>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidDataException(FormatText("ClassificationResourceIsEmpty", name));
    }
}
