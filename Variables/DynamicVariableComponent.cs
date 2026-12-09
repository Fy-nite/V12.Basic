using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Variables;

public enum DynamicVariableType
{
    String,
    Float,
    Int,
    Bool,
    Vector3,
}

/// <summary>
/// One authored named value. This is the generic provider; rich components such
/// as <c>MediaItemComponent</c> implement <see cref="IDynamicVariableProvider"/>
/// directly and do not need six of these.
/// </summary>
[ComponentEntry("GAMEPLAY", "Dynamic Variable", SortOrder = 20, Icon = "variable")]
public sealed class DynamicVariableComponent : ComponentBase, IDynamicVariableProvider
{
    public string VariableName { get; set; } = "";
    public DynamicVariableType Type { get; set; } = DynamicVariableType.String;

    public string StringValue { get; set; } = "";
    public float FloatValue { get; set; }
    public int IntValue { get; set; }
    public bool BoolValue { get; set; }
    public Vector3 VectorValue { get; set; }

    public override string Name => "DynamicVariable";
    public override string Description => "A named value exposed to a dynamic variable space";

    public bool TryGetVariable(string name, out DynamicValue value)
    {
        if (!Matches(name))
        {
            value = DynamicValue.None;
            return false;
        }

        value = Type switch
        {
            DynamicVariableType.String => DynamicValue.FromString(StringValue),
            DynamicVariableType.Float => DynamicValue.FromFloat(FloatValue),
            DynamicVariableType.Int => DynamicValue.FromInt(IntValue),
            DynamicVariableType.Bool => DynamicValue.FromBool(BoolValue),
            DynamicVariableType.Vector3 => DynamicValue.FromVector(VectorValue),
            _ => DynamicValue.None,
        };

        return value.Type != DynamicValueType.None;
    }

    public bool TrySetVariable(string name, DynamicValue value)
    {
        if (!Matches(name))
            return false;

        bool written = Type switch
        {
            DynamicVariableType.String => value.TryGetString(out _),
            DynamicVariableType.Float => value.TryGetFloat(out _),
            DynamicVariableType.Int => value.TryGetInt(out _),
            DynamicVariableType.Bool => value.TryGetBool(out _),
            DynamicVariableType.Vector3 => value.TryGetVector(out _),
            _ => false,
        };

        if (!written)
            return false;

        switch (Type)
        {
            case DynamicVariableType.String:
                value.TryGetString(out var text);
                StringValue = text;
                break;
            case DynamicVariableType.Float:
                value.TryGetFloat(out var number);
                FloatValue = number;
                break;
            case DynamicVariableType.Int:
                value.TryGetInt(out var integer);
                IntValue = integer;
                break;
            case DynamicVariableType.Bool:
                value.TryGetBool(out var flag);
                BoolValue = flag;
                break;
            case DynamicVariableType.Vector3:
                value.TryGetVector(out var vector);
                VectorValue = vector;
                break;
            default:
                return false;
        }

        MarkDirty();
        return true;
    }

    private bool Matches(string name)
        => !string.IsNullOrWhiteSpace(VariableName)
           && string.Equals(VariableName, name, StringComparison.OrdinalIgnoreCase);

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Dynamic Variable");
        inspector.String("Name", () => VariableName, v => VariableName = v);
        inspector.Enum("Type", () => Type, v => Type = v);

        switch (Type)
        {
            case DynamicVariableType.String:
                inspector.String("Value", () => StringValue, v => StringValue = v);
                break;
            case DynamicVariableType.Float:
                inspector.Float("Value", () => FloatValue, v => FloatValue = v);
                break;
            case DynamicVariableType.Int:
                inspector.Int("Value", () => IntValue, v => IntValue = v);
                break;
            case DynamicVariableType.Bool:
                inspector.Bool("Value", () => BoolValue, v => BoolValue = v);
                break;
            case DynamicVariableType.Vector3:
                inspector.ReadOnly("Value", VectorValue);
                break;
        }
    }
}
