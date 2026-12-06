using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ExamProctoring.Application.Auth;
using ExamProctoring.Application.Common;

namespace ExamProctoring.Application.Accounts.Students;

// Academic ID and National ID rules (Phase 11, B3, Q13). Both are kept as text so leading zeros survive. Values are
// never logged; error messages never repeat them.
public static class AcademicIdentityRules
{
    public const int MaxIdentifierLength = 50;

    // Trims, removes spaces and invisible characters, turns Arabic-Indic digits into 0-9, and turns a number that Excel
    // stored in scientific notation ("2.9801011234567E+13") or with a trailing ".0" back into its digits.
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format)
                continue;
            builder.Append(ch switch
            {
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                _ => ch,
            });
        }

        var text = builder.ToString();
        if ((text.Contains('E') || text.Contains('e') || text.EndsWith(".0", StringComparison.Ordinal))
            && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && number == decimal.Truncate(number) && number >= 0)
            return number.ToString("0", CultureInfo.InvariantCulture);
        return text;
    }

    public static string? AcademicIdError(string academicId, StudentAccountOptions options)
    {
        if (academicId.Length == 0)
            return "Academic ID is required.";
        if (academicId.Length > MaxIdentifierLength)
            return $"Academic ID must be at most {MaxIdentifierLength} characters.";
        return Regex.IsMatch(academicId, options.AcademicIdPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
            ? null
            : "Academic ID has an invalid format.";
    }

    public static string? NationalIdError(string nationalId, NationalIdFormat format)
    {
        if (nationalId.Length == 0)
            return "National ID is required.";
        return format switch
        {
            NationalIdFormat.Any => nationalId.Length is >= 5 and <= 20 && nationalId.All(char.IsAsciiLetterOrDigit)
                ? null
                : "National ID must be 5 to 20 letters and digits.",
            _ => IsValidEgyptian(nationalId) ? null : "National ID must be a valid 14-digit Egyptian National ID number.",
        };
    }

    // 14 digits: century (2 = 1900s, 3 = 2000s), birth date YYMMDD, governorate (2 digits), sequence and check digit.
    public static bool IsValidEgyptian(string nationalId)
    {
        if (nationalId.Length != 14 || !nationalId.All(char.IsAsciiDigit))
            return false;
        var century = nationalId[0] switch { '2' => 1900, '3' => 2000, _ => 0 };
        if (century == 0)
            return false;
        var year = century + int.Parse(nationalId.AsSpan(1, 2), CultureInfo.InvariantCulture);
        var month = int.Parse(nationalId.AsSpan(3, 2), CultureInfo.InvariantCulture);
        var day = int.Parse(nationalId.AsSpan(5, 2), CultureInfo.InvariantCulture);
        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
    }

    // {AcademicId}@{UniversityDomain} (U-6), lower case.
    public static string UniversityEmail(string academicId, StudentAccountOptions options) =>
        $"{academicId}@{options.UniversityDomain.Trim().TrimStart('@')}".ToLowerInvariant();

    public static bool IsValidUniversityEmail(string email) => EmailRules.IsValid(email);

    // HMAC-SHA256 of the normalized National ID, hex. Never reversible without the key; never logged.
    public static string NationalIdHash(string nationalId, byte[] key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(nationalId.ToUpperInvariant())));

    // For comparing a sheet name with an account name: case, extra spaces and Arabic letter variants ignored.
    public static string NameKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                    builder.Append(' ');
                continue;
            }

            builder.Append(ch switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ـ' => '\0',
                _ => ch,
            });
        }

        return builder.ToString().Replace("\0", string.Empty).Trim();
    }
}
