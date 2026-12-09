namespace V12.Basic.Variables;

/// <summary>
/// Something that exposes named values to a <see cref="DynamicVariableSpaceComponent"/>.
/// A provider is only visible while it sits under the space's element, so the
/// same media item is readable inside a drive and invisible on the shelf.
/// </summary>
public interface IDynamicVariableProvider
{
    bool TryGetVariable(string name, out DynamicValue value);

    /// <summary>
    /// Write a named value. Providers that expose authored or derived data
    /// (media items, model parts) keep the default false and stay read-only.
    /// </summary>
    bool TrySetVariable(string name, DynamicValue value) => false;
}
