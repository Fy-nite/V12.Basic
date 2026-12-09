using System;
using System.Globalization;
using System.Reflection;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Networking;

namespace V12.Basic.Commands;

/// <summary>
/// Sets one writable component property and restores the previous value on
/// undo. Values are converted to the property type once, so apply and undo use
/// the same representation.
/// </summary>
public sealed class PropertyCommand : IWorldCommand
{
    private readonly IWorldElement _element;
    private readonly IComponent _component;
    private readonly PropertyInfo _property;
    private readonly object? _oldValue;
    private readonly object? _newValue;

    private PropertyCommand(
        IWorldElement element,
        IComponent component,
        PropertyInfo property,
        object? oldValue,
        object? newValue)
    {
        _element = element;
        _component = component;
        _property = property;
        _oldValue = oldValue;
        _newValue = newValue;
    }

    public string Description => $"Set {_property.Name}";

    public IWorldElement Element => _element;
    public IComponent Component => _component;
    public string PropertyName => _property.Name;
    public Type PropertyType => _property.PropertyType;
    public object? OldValue => _oldValue;
    public object? NewValue => _newValue;

    public void Apply(World world) => Set(_newValue);

    public void Undo(World world) => Set(_oldValue);

    public static PropertyCommand? TryCreate(
        IWorldElement element,
        IComponent component,
        string propertyName,
        object? value)
    {
        if (element == null || component == null || string.IsNullOrWhiteSpace(propertyName))
            return null;

        var property = component.GetType().GetProperty(
            propertyName,
            BindingFlags.Public | BindingFlags.Instance);

        if (property == null || !property.CanWrite)
            return null;

        if (!TryConvert(value, property.PropertyType, out var converted))
            return null;

        var oldValue = property.GetValue(component);
        return new PropertyCommand(element, component, property, oldValue, converted);
    }

    private void Set(object? value)
    {
        _property.SetValue(_component, value);
        _component.RaiseDirty();
    }

    private static bool TryConvert(object? value, Type target, out object? converted)
    {
        var underlying = Nullable.GetUnderlyingType(target);

        if (value == null)
        {
            converted = target.IsValueType && underlying == null
                ? Activator.CreateInstance(target)
                : null;
            return true;
        }

        if (target.IsInstanceOfType(value))
        {
            converted = value;
            return true;
        }

        if (underlying != null && underlying.IsInstanceOfType(value))
        {
            converted = value;
            return true;
        }

        if (target.IsEnum)
        {
            try
            {
                converted = value is string text
                    ? Enum.Parse(target, text, ignoreCase: true)
                    : Enum.ToObject(target, value);
                return true;
            }
            catch
            {
                converted = null;
                return false;
            }
        }

        if (target == typeof(Guid) && value is string guidText)
        {
            if (Guid.TryParse(guidText, out var guid))
            {
                converted = guid;
                return true;
            }

            converted = null;
            return false;
        }

        try
        {
            converted = Convert.ChangeType(value, underlying ?? target, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            converted = null;
            return false;
        }
    }
}
