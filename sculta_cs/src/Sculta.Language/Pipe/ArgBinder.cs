using System;
using System.Collections.Generic;
using Sculta.Application.Observations;

namespace Sculta.Language.Pipe;

internal sealed class ArgBinder
{
    private readonly string _callee;
    private readonly int _line;
    private readonly List<PipeValue> _positional;
    private readonly Dictionary<string, PipeValue> _named;
    private readonly HashSet<string> _consumedKwargs = new(StringComparer.Ordinal);
    private int _posCursor;

    public ArgBinder(
        string callee,
        int line,
        List<PipeValue> positional,
        Dictionary<string, PipeValue> named)
    {
        _callee = callee;
        _line = line;
        _positional = positional;
        _named = named;
    }

    public string Context => $"Line {_line}: {_callee}()";

    public int RemainingPositional => _positional.Count - _posCursor;

    public PipeValue Require(string name, params string[] aliases)
    {
        if (TryGetNamed(name, aliases, out PipeValue? val))
        {
            return val!;
        }

        if (_posCursor < _positional.Count)
        {
            return _positional[_posCursor++];
        }

        throw new FormatException($"{Context}: missing argument '{name}'.");
    }

    public PipeValue? Optional(string name, params string[] aliases)
    {
        if (TryGetNamed(name, aliases, out PipeValue? val))
        {
            return val;
        }

        if (_posCursor < _positional.Count)
        {
            return _positional[_posCursor++];
        }

        return null;
    }

    public PipeValue? OptionalNamedOnly(string name, params string[] aliases) =>
        TryGetNamed(name, aliases, out PipeValue? val) ? val : null;

    public double RequireNumber(string name, params string[] aliases) =>
        Require(name, aliases).ExpectNumber(Context);

    public double OptionalNumber(string name, double defaultValue, params string[] aliases) =>
        Optional(name, aliases)?.ExpectNumber(Context) ?? defaultValue;

    public int OptionalInt(string name, int defaultValue, params string[] aliases) =>
        Optional(name, aliases)?.ExpectInt(Context) ?? defaultValue;

    public bool OptionalBool(string name, bool defaultValue, params string[] aliases) =>
        Optional(name, aliases)?.ExpectBool(Context) ?? defaultValue;

    public string RequireString(string name, params string[] aliases) =>
        Require(name, aliases).ExpectString(Context);

    public string OptionalString(string name, string defaultValue, params string[] aliases) =>
        Optional(name, aliases)?.ExpectString(Context) ?? defaultValue;

    public void EnsureAllConsumed(IReadOnlyList<string> validNames)
    {
        if (_posCursor < _positional.Count)
        {
            throw new FormatException(
                $"{Context}: too many positional arguments ({_positional.Count} given, max {_posCursor}; valid: {string.Join(", ", validNames)}).");
        }

        foreach (string key in _named.Keys)
        {
            if (!_consumedKwargs.Contains(key))
            {
                string? hint = ObservationFormatter.SuggestClosest(key, validNames);
                string suggest = hint is not null ? $" — did you mean '{hint}'?" : string.Empty;
                throw new FormatException(
                    $"{Context}: unknown keyword argument '{key}'{suggest} (valid: {string.Join(", ", validNames)}).");
            }
        }
    }

    private bool TryGetNamed(string primary, string[] aliases, out PipeValue? value)
    {
        if (_named.TryGetValue(primary, out value))
        {
            _consumedKwargs.Add(primary);
            return true;
        }

        for (int i = 0; i < aliases.Length; i++)
        {
            if (_named.TryGetValue(aliases[i], out value))
            {
                _consumedKwargs.Add(aliases[i]);
                return true;
            }
        }

        value = null;
        return false;
    }
}

