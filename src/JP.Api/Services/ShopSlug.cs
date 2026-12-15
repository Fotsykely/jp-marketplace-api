using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace JP.Api.Services;

/// <summary>Why a slug was refused.</summary>
public enum SlugProblem
{
    Invalid,  // wrong length or wrong characters
    Reserved, // well formed, but the word is kept for the site itself
    Taken     // already used by another shop. Never returned by ShopSlug.Validate: only the database knows
}

/// <summary>
/// Rules for a shop slug, the part of the public URL after /b/ (e.g. "mialy" in /b/mialy).
/// Pure functions with no database access: uniqueness is checked elsewhere, because only the
/// database knows which slugs are taken.
/// </summary>
public static partial class ShopSlug
{
    public const int MinLength = 3;
    public const int MaxLength = 40;

    // Words that would clash with a route of the site or of the API
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "admin", "api", "compte", "vendre", "catalogue", "connexion", "inscription", "aide",
        "slug-available" // /api/shops/slug-available is a literal route: a shop with this slug would be unreachable
    };

    // Lowercase letters and digits, in groups separated by ONE dash; no dash at either end.
    // \z (not $): in .NET "$" also matches before a trailing newline, so "abc\n" would pass.
    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex WellFormed();

    /// <summary>Null when the slug is acceptable, otherwise the reason it is not.</summary>
    public static SlugProblem? Validate(string? slug)
    {
        if (slug is null || slug.Length is < MinLength or > MaxLength || !WellFormed().IsMatch(slug))
            return SlugProblem.Invalid;

        return Reserved.Contains(slug) ? SlugProblem.Reserved : null;
    }

    /// <summary>"mialy" + 2 gives "mialy-2". The base is cut when needed so the result still fits in 40 characters.</summary>
    public static string WithSuffix(string slug, int number)
    {
        var suffix = $"-{number}";
        var room = MaxLength - suffix.Length;
        var start = slug.Length > room ? slug[..room].TrimEnd('-') : slug;
        return start + suffix;
    }

    /// <summary>
    /// The first usable slug: the base itself, then base-2, base-3... skipping the ones that are
    /// <paramref name="taken"/>, reserved or badly formed (e.g. too short).
    /// </summary>
    /// <exception cref="ArgumentException">The base contains characters a slug can never have.</exception>
    public static string FirstFree(string baseSlug, ISet<string> taken)
    {
        if (!WellFormed().IsMatch(baseSlug))
            throw new ArgumentException("Not a slug: run the text through FromName first.", nameof(baseSlug));

        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? baseSlug : WithSuffix(baseSlug, n);
            if (Validate(candidate) is null && !taken.Contains(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Proposes a slug from a shop name: "Boutique de Mélanie" gives "boutique-de-melanie".
    /// The result is only a proposal: it can be empty or too short (name "!!"), or reserved
    /// (name "Admin"), so run it through <see cref="Validate"/> before using it.
    /// </summary>
    public static string FromName(string name)
    {
        // Letters that do not break down into "letter + accent" must be handled by hand
        var text = name.Trim().ToLowerInvariant()
            .Replace("œ", "oe").Replace("æ", "ae").Replace("ß", "ss");

        // FormD splits "é" into "e" + a separate accent mark, which we then drop
        var slug = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;

            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
                slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-') // any other character becomes ONE dash, never at the start
                slug.Append('-');
        }

        var result = slug.ToString().TrimEnd('-');
        // Cutting can leave a dash at the end: trim again
        return result.Length > MaxLength ? result[..MaxLength].TrimEnd('-') : result;
    }
}
