using System;
using System.Numerics;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Variables;

public enum DynamicValueType
{
    None,
    String,
    Float,
    Int,
    Bool,
    Vector3,
    Element,
}

/// <summary>
/// One typed value exposed through a <see cref="IDynamicVariableProvider"/>.
/// The type tag keeps WorldML and the inspector simple: a provider can expose
/// strings, numbers, booleans, vectors or an element without a generic
/// component per type.
/// </summary>
public readonly struct DynamicValue
{
    private DynamicValue(
        DynamicValueType type,
        string? stringValue,
        float floatValue,
        int intValue,
        bool boolValue,
        Vector3 vectorValue,
        IWorldElement? elementValue)
    {
        Type = type;
        StringValue = stringValue;
        FloatValue = floatValue;
        IntValue = intValue;
        BoolValue = boolValue;
        VectorValue = vectorValue;
        ElementValue = elementValue;
    }

    public DynamicValueType Type { get; }
    public string? StringValue { get; }
    public float FloatValue { get; }
    public int IntValue { get; }
    public bool BoolValue { get; }
    public Vector3 VectorValue { get; }
    public IWorldElement? ElementValue { get; }

    public static DynamicValue None => default;

    public static DynamicValue FromString(string? value) =>
        new(DynamicValueType.String, value ?? string.Empty, 0f, 0, false, default, null);

    public static DynamicValue FromFloat(float value) =>
        new(DynamicValueType.Float, null, value, 0, false, default, null);

    public static DynamicValue FromInt(int value) =>
        new(DynamicValueType.Int, null, 0f, value, false, default, null);

    public static DynamicValue FromBool(bool value) =>
        new(DynamicValueType.Bool, null, 0f, 0, value, default, null);

    public static DynamicValue FromVector(Vector3 value) =>
        new(DynamicValueType.Vector3, null, 0f, 0, false, value, null);

    public static DynamicValue FromElement(IWorldElement? value) =>
        new(DynamicValueType.Element, null, 0f, 0, false, default, value);

    public bool TryGetString(out string value)
    {
        if (Type == DynamicValueType.String)
        {
            value = StringValue ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    public bool TryGetFloat(out float value)
    {
        switch (Type)
        {
            case DynamicValueType.Float:
                value = FloatValue;
                return true;
            case DynamicValueType.Int:
                value = IntValue;
                return true;
            default:
                value = 0f;
                return false;
        }
    }

    public bool TryGetInt(out int value)
    {
        switch (Type)
        {
            case DynamicValueType.Int:
                value = IntValue;
                return true;
            case DynamicValueType.Float:
                value = (int)FloatValue;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    public bool TryGetBool(out bool value)
    {
        if (Type == DynamicValueType.Bool)
        {
            value = BoolValue;
            return true;
        }

        value = false;
        return false;
    }

    public bool TryGetVector(out Vector3 value)
    {
        if (Type == DynamicValueType.Vector3)
        {
            value = VectorValue;
            return true;
        }

        value = default;
        return false;
    }

    public bool TryGetElement(out IWorldElement? value)
    {
        if (Type == DynamicValueType.Element)
        {
            value = ElementValue;
            return true;
        }

        value = null;
        return false;
    }

    public string AsString() => Type switch
    {
        DynamicValueType.String => StringValue ?? string.Empty,
        DynamicValueType.Float => FloatValue.ToString("0.###"),
        DynamicValueType.Int => IntValue.ToString(),
        DynamicValueType.Bool => BoolValue ? "True" : "False",
        DynamicValueType.Vector3 => $"{VectorValue.X:0.###},{VectorValue.Y:0.###},{VectorValue.Z:0.###}",
        DynamicValueType.Element => ElementValue?.Name ?? "(element)",
        _ => string.Empty,
    };
}
