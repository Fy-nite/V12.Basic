using System;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Commands;

/// <summary>
/// Replaces a material's editable surface with a snapshot and restores the
/// previous snapshot on undo. This is the paint-mode counterpart to the
/// single-property <see cref="PropertyCommand"/>.
/// </summary>
public sealed class MaterialCommand : IWorldCommand
{
    private readonly IWorldElement _element;
    private readonly MaterialComponent _material;
    private readonly MaterialState _before;
    private readonly MaterialState _after;

    public MaterialCommand(
        IWorldElement element,
        MaterialComponent material,
        MaterialState after)
    {
        _element = element ?? throw new ArgumentNullException(nameof(element));
        _material = material ?? throw new ArgumentNullException(nameof(material));
        _after = after?.Copy() ?? throw new ArgumentNullException(nameof(after));
        _before = MaterialState.Capture(material);
    }

    public string Description => "Material";

    public IWorldElement Element => _element;
    public MaterialComponent Material => _material;
    public MaterialState Before => _before;
    public MaterialState After => _after;

    public void Apply(World world) => _after.Apply(_material);

    public void Undo(World world) => _before.Apply(_material);
}
