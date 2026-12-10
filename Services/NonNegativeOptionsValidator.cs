using System.Reflection;
using Microsoft.Extensions.Options;

namespace TuringTown.Services;

/// <summary>
/// Refuses, at start-up, a settings section with a negative number in it: every timing, count and delay in the game
/// sections is zero or more, so a negative value is a typo that would otherwise surface mid-game.
/// </summary>
public sealed class NonNegativeOptionsValidator<TOptions>(string sectionName) : IValidateOptions<TOptions> where TOptions : class
{
    private static readonly PropertyInfo[] Numbers = typeof(TOptions)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && IsNumber(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType))
        .ToArray();

    public ValidateOptionsResult Validate(string? name, TOptions options)
    {
        string[] negative = Numbers
            .Where(p => p.GetValue(options) is { } value && Convert.ToDouble(value) < 0)
            .Select(p => $"{sectionName}:{p.Name}")
            .ToArray();
        return negative.Length == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"These settings must not be negative: {string.Join(", ", negative)}.");
    }

    private static bool IsNumber(Type t) => t == typeof(int) || t == typeof(long) || t == typeof(double) || t == typeof(float) || t == typeof(decimal);
}
