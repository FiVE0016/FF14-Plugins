using System.Reflection;

namespace LocalToolkit;

// Reborn exposes queue entries and movement requests as fields. The original exposes properties.
internal sealed class BossMember
{
    private readonly FieldInfo? field;
    private readonly PropertyInfo? property;
    internal Type ValueType { get; }
    internal MethodInfo? Getter => property?.GetMethod;
    internal MethodInfo? Setter => property?.SetMethod;

    internal BossMember(Type owner, string name, bool reborn)
    {
        if (reborn) field = owner.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        else property = owner.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        ValueType = field?.FieldType ?? property?.PropertyType ?? throw new MissingMemberException(owner.Name, name);
    }

    internal object? GetValue(object? instance) => field != null
        ? field.GetValue(instance) : property!.GetValue(instance);

    internal void SetValue(object? instance, object? value)
    {
        if (field != null) field.SetValue(instance, value);
        else property!.SetValue(instance, value);
    }
}
