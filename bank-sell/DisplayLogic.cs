using System.Reflection;

namespace BankBulkSell;

public static class DisplayLogic
{
    public const string Uncategorized = "未分类";

    public static string GroupKey(IReadOnlyList<string>? categories)
    {
        if (categories is { Count: > 0 } && !string.IsNullOrWhiteSpace(categories[0]))
            return categories[0];
        return Uncategorized;
    }

    public static string GroupTitle(string key, int order)
    {
        if (key != Uncategorized && string.IsNullOrWhiteSpace(key))
            return "标签 " + order;
        return key;
    }

    public static string LocalizedText(object? displayName, string fallbackId)
    {
        if (displayName != null)
        {
            try
            {
                var plural = displayName.GetType().GetInterface("IPluralString");
                var singular = plural?.GetProperty("Singular")?.GetValue(displayName) as string;
                if (!string.IsNullOrWhiteSpace(singular))
                {
                    var translate = AppDomain.CurrentDomain.GetAssemblies()
                        .FirstOrDefault(assembly => assembly.GetName().Name == "GamesByMalcs.Melvor2")
                        ?.GetType("GamesByMalcs.Melvor2.Localization.Translate");
                    var method = translate?.GetMethod("Format", BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(string), typeof(object[]) }, null);
                    var translated = method?.Invoke(null, new object[] { singular, Array.Empty<object>() }) as string;
                    if (!string.IsNullOrWhiteSpace(translated) && translated != singular)
                        return translated;
                }
            }
            catch (Exception)
            {
            }

            try
            {
                var plural = displayName.GetType().GetInterface("IPluralString");
                var singular = plural?.GetProperty("Singular")?.GetValue(displayName) as string;
                var method = displayName.GetType().GetMethod("GetPluralText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var localized = method?.Invoke(displayName, new object[] { 1 }) as string;
                if (!string.IsNullOrWhiteSpace(localized))
                    return localized;
            }
            catch (Exception)
            {
            }

            try
            {
                var localized = displayName.GetType().GetInterface("ILocalizedString");
                var text = localized?.GetProperty("Text")?.GetValue(displayName) as string;
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            catch (Exception)
            {
            }

            try
            {
                var text = displayName.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(displayName) as string;
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            catch (Exception)
            {
            }

            try
            {
                var text = displayName.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            catch (Exception)
            {
            }
        }

        return string.IsNullOrWhiteSpace(fallbackId) ? "物品" : fallbackId;
    }
}
