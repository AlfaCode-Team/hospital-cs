using System;
using System.Collections.Generic;

namespace Hospital.Screens.Domain;

/// <summary>
/// A form was filled in wrongly, field by field.
/// </summary>
/// <remarks>
/// It carries the errors PER FIELD rather than one sentence, because the console
/// puts each message under the input it belongs to. A single "check your
/// entries" makes a clerk hunt through forty fields of a theatre case.
/// </remarks>
public sealed class ScreenValidationException : Exception
{
    public ScreenValidationException(IReadOnlyDictionary<string, string> errors)
        : base("some of what was entered cannot be saved.") => Errors = errors;

    public IReadOnlyDictionary<string, string> Errors { get; }
}
