using System;
using System.Collections.Generic;
using V12.Core;

namespace V12.Basic.Tools;

/// <summary>
/// Constructs tools by id. This is a factory, not a runtime mode registry: it
/// only decides which object to build, and the <see cref="ToolComponent"/> still
/// owns exactly one active tool at a time.
/// </summary>
public sealed class ToolFactory
{
    private readonly Dictionary<string, Func<ITool>> _factories =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Ids => _factories.Keys;

    public void Register(string id, Func<ITool> factory)
    {
        if (string.IsNullOrWhiteSpace(id) || factory == null)
            return;

        _factories[id] = factory;
    }

    public bool Unregister(string id)
        => !string.IsNullOrWhiteSpace(id) && _factories.Remove(id);

    public ITool? Create(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_factories.TryGetValue(id, out var factory))
            return null;

        try
        {
            return factory();
        }
        catch (Exception ex)
        {
            GameRoot.Log?.Error(ex, "[Tools] Factory for '{ToolId}' threw", id);
            return null;
        }
    }
}
