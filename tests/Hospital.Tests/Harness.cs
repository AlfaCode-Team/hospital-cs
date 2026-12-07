using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Hospital.Tests;

public sealed class AssertionFailedException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed record TestCase(string Area, string Name, Func<Task> Body);

/// <summary>The tests to run, in the order they were added.</summary>
public sealed class TestRegistry
{
    private readonly List<TestCase> _cases = [];

    public IReadOnlyList<TestCase> Cases => _cases;

    public void Add(string area, string name, Func<Task> body) => _cases.Add(new TestCase(area, name, body));
}

public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new AssertionFailedException(message ?? "Expected true.");
        }
    }

    public static void False(bool condition, string? message = null) => True(!condition, message ?? "Expected false.");

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new AssertionFailedException(
                (message is null ? "" : message + "\n") + $"  expected: {expected}\n  actual:   {actual}");
        }
    }

    public static T NotNull<T>(T? value, string? message = null)
        where T : class =>
        value ?? throw new AssertionFailedException(message ?? $"Expected a {typeof(T).Name}, got null.");

    public static void Null<T>(T? value, string? message = null)
        where T : class
    {
        if (value is not null)
        {
            throw new AssertionFailedException(message ?? $"Expected null, got {value}.");
        }
    }

    /// <summary>
    /// A NULLABLE VALUE TYPE, which the reference-type overload cannot take.
    /// </summary>
    /// <remarks>
    /// Needed because "no BMI" is <c>double?</c> null, and that is a distinct
    /// answer from 0.0 — asserting it is how the centimetres/metres mistake is
    /// kept out.
    /// </remarks>
    public static void Null<T>(T? value, string? message = null)
        where T : struct
    {
        if (value is not null)
        {
            throw new AssertionFailedException(message ?? $"Expected null, got {value}.");
        }
    }

    public static TException Throws<TException>(Action action, string? message = null)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException expected)
        {
            return expected;
        }
        catch (Exception other)
        {
            throw new AssertionFailedException(
                (message is null ? "" : message + "\n")
                + $"  expected {typeof(TException).Name}, got {other.GetType().Name}: {other.Message}",
                other);
        }

        throw new AssertionFailedException(
            (message is null ? "" : message + "\n") + $"  expected {typeof(TException).Name}, nothing was thrown.");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string? message = null)
        where TException : Exception
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (TException expected)
        {
            return expected;
        }
        catch (Exception other)
        {
            throw new AssertionFailedException(
                (message is null ? "" : message + "\n")
                + $"  expected {typeof(TException).Name}, got {other.GetType().Name}: {other.Message}",
                other);
        }

        throw new AssertionFailedException(
            (message is null ? "" : message + "\n") + $"  expected {typeof(TException).Name}, nothing was thrown.");
    }

    public static void Contains(string haystack, string needle, string? message = null)
    {
        if (!haystack.Contains(needle, StringComparison.Ordinal))
        {
            throw new AssertionFailedException(
                (message is null ? "" : message + "\n") + $"  \"{needle}\" is not in:\n  {haystack}");
        }
    }

    public static void Fail(string reason) => throw new AssertionFailedException(reason);
}

public static class TestRunner
{
    public static async Task<int> RunAsync(TestRegistry registry, string? filter, TextWriter output)
    {
        var cases = new List<TestCase>();

        foreach (var test in registry.Cases)
        {
            if (filter is null
                || test.Area.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                cases.Add(test);
            }
        }

        if (cases.Count == 0)
        {
            output.WriteLine($"Nothing matched \"{filter}\".");

            return 2;
        }

        var clock = Stopwatch.StartNew();
        var area = "";
        var failures = new List<(TestCase Test, Exception Error)>();

        foreach (var test in cases)
        {
            if (test.Area != area)
            {
                area = test.Area;
                output.WriteLine();
                output.WriteLine("  " + area);
            }

            try
            {
                await test.Body().ConfigureAwait(false);
                output.WriteLine($"    ok    {test.Name}");
            }
            catch (Exception e)
            {
                failures.Add((test, e));
                output.WriteLine($"    FAIL  {test.Name}");
            }
        }

        output.WriteLine();

        foreach (var (test, error) in failures)
        {
            output.WriteLine($"  FAILED  {test.Area} / {test.Name}");
            output.WriteLine("  " + error.Message.Replace("\n", "\n  ", StringComparison.Ordinal));

            if (error is not AssertionFailedException)
            {
                output.WriteLine("  " + error.StackTrace);
            }

            output.WriteLine();
        }

        output.WriteLine(
            $"  {cases.Count - failures.Count}/{cases.Count} passed in {clock.ElapsedMilliseconds} ms.");
        output.WriteLine();

        return failures.Count == 0 ? 0 : 1;
    }
}
