using System;
using System.Collections.Generic;
using System.Globalization;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Checks a submitted form against the field rules the cloud declared.
/// </summary>
/// <remarks>
/// <para>
/// THE SAME RULES THE CLOUD WOULD APPLY, which is the point of taking them from
/// its declaration rather than writing them again here. A row written at a
/// branch desk is pushed to the cloud later; if this node accepted a value the
/// cloud will refuse, the refusal arrives hours afterwards, as a sync rejection,
/// about a record the clerk has long since finished with. Checking here means
/// the clerk is told while they are still standing there.
/// </para>
/// </remarks>
internal static class FieldCheck
{
    internal static IReadOnlyDictionary<string, string> Check(
        ActionSpec action,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyCollection<string> mandatory)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var group in action.Groups)
        {
            foreach (var field in group.Fields)
            {
                if (field.ArgsOnly)
                {
                    continue;
                }

                values.TryGetValue(field.Name, out var raw);

                var text = raw?.ToString();

                if (string.IsNullOrWhiteSpace(text))
                {
                    // REQUIRED BY THE FORM, OR BY THE TABLE. The cloud's
                    // declaration is the first word on this and the branch
                    // schema is the last: a column that is NOT NULL with no
                    // default cannot be left blank whatever the form says.
                    if (field.Required || mandatory.Contains(field.Name))
                    {
                        errors[field.Name] = $"{field.Label} is needed.";
                    }

                    continue;
                }

                var problem = Problem(field, text!);

                if (problem is not null)
                {
                    errors[field.Name] = problem;
                }
            }
        }

        return errors;
    }

    private static string? Problem(Field field, string text) =>
        field.Type switch
        {
            "number" => Number(field, text),
            "select" => Choice(field, text),
            "date" => Date(field, text),
            _ => Length(field, text),
        };

    private static string? Number(Field field, string text)
    {
        if (!decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
        {
            return $"{field.Label} has to be a number.";
        }

        if (field.Min is { } min && value < min)
        {
            return $"{field.Label} cannot be less than {min}.";
        }

        if (field.Max is { } max && value > max)
        {
            return $"{field.Label} cannot be more than {max}.";
        }

        return null;
    }

    private static string? Choice(Field field, string text) =>
        field.Options is null || field.Options.ContainsKey(text)
            ? null
            : $"{field.Label} is not one of the choices.";

    private static string? Date(Field field, string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _)
            ? null
            : $"{field.Label} is not a date this node understands.";

    /// <summary>
    /// For text, <c>max</c> is a LENGTH; for a number it was a value.
    /// </summary>
    /// <remarks>
    /// The cloud's declaration uses one key for both and the field's type is
    /// what says which. Reading it the wrong way round would cap a patient's
    /// name at two hundred rather than allowing two hundred characters of it.
    /// </remarks>
    private static string? Length(Field field, string text) =>
        field.Max is { } max && text.Length > max
            ? $"{field.Label} is longer than {max} characters."
            : null;
}
