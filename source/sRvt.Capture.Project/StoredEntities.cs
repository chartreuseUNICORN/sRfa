using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using static sRvt.Capture.Project.ReadyMade;

namespace sRvt.Capture.Project;

/// <summary>
/// What add-ins stored on an element: an entity for each schema, with its fields by name. A schema that
/// this program may not read is named and has no fields.
/// </summary>
/// <remarks>
/// The API reads a field through a generic method for the type of the field, and wants a unit for a number with one. A
/// number is recorded in the units of the API, as every other number of the capture is, so a reader needs no unit.
/// </remarks>
internal static class StoredEntities
{
    private static readonly MethodInfo Read = Getter(typeof(Field));
    private static readonly MethodInfo ReadInUnit = Getter(typeof(Field), typeof(ForgeTypeId));

    private static MethodInfo Getter(params Type[] parameters) => typeof(Entity).GetMethods().Single(m =>
        m.Name == nameof(Entity.Get) && m.IsGenericMethodDefinition && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters));

    /// <summary>The entities by the GUID of their schema.</summary>
    public static ValueNode Of(CaptureContext context, Element element) =>
        MapOver(element.GetEntitySchemaGuids(), g => g.ToString("D", CultureInfo.InvariantCulture), guid =>
        {
            // Not disposed, here and below: nothing says that the object is not the one that the session uses.
            var schema = Schema.Lookup(guid);
            if (schema is null)
                return ValueNode.FromObject(typeof(Entity).FullName!, Members((nameof(Entity.Schema), ValueNode.Null())));

            var members = Members((nameof(Entity.Schema), Named(schema)));
            if (schema.ReadAccessGranted())
            {
                members[nameof(Entity.Get)] = Guarded(() =>
                {
                    using var entity = element.GetEntity(schema);
                    return Fields(context, entity, schema);
                });
            }

            GC.KeepAlive(schema);
            GC.KeepAlive(element);
            return ValueNode.FromObject(typeof(Entity).FullName!, members);
        });

    private static ValueNode Named(Schema schema) => ValueNode.FromObject(typeof(Schema).FullName!, Members(
        (nameof(Schema.GUID), Guarded(() => ValueNode.FromString(schema.GUID.ToString("D", CultureInfo.InvariantCulture)))),
        (nameof(Schema.SchemaName), Guarded(() => ValueNode.FromString(schema.SchemaName ?? ""))),
        (nameof(Schema.VendorId), Guarded(() => ValueNode.FromString(schema.VendorId ?? ""))),
        (nameof(Schema.ReadAccessGranted), Guarded(() => ValueNode.FromBool(schema.ReadAccessGranted())))));

    private static ValueNode Fields(CaptureContext context, Entity entity, Schema schema) =>
        MapOver(schema.ListFields(), f => f.FieldName, field => Value(context, entity, field));

    private static ValueNode Value(CaptureContext context, Entity entity, Field field)
    {
        var item = field.ValueType;
        var type = field.ContainerType switch
        {
            ContainerType.Array => typeof(IList<>).MakeGenericType(item),
            ContainerType.Map => typeof(IDictionary<,>).MakeGenericType(field.KeyType, item),
            _ => item
        };

        Func<double, double> toInternal = n => n;
        if (item == typeof(double) || item == typeof(float) || item == typeof(XYZ) || item == typeof(UV))
        {
            var spec = field.GetSpecTypeId();
            var unit = Unit(spec);
            var number = ReadInUnit.MakeGenericMethod(type).Invoke(entity, new object[] { field, unit });
            if (UnitUtils.IsMeasurableSpec(spec))
                toInternal = n => UnitUtils.ConvertToInternalUnits(n, unit);
            return Encode(number);
        }

        return Encode(Read.MakeGenericMethod(type).Invoke(entity, new object[] { field }));

        ValueNode Encode(object? stored) => stored switch
        {
            null => ValueNode.Null(),
            Entity sub => SubEntity(context, sub, field),
            double number => ValueNode.FromDouble(toInternal(number)),
            float number => ValueNode.FromDouble(toInternal(number)),
            XYZ point => context.Encode(new XYZ(toInternal(point.X), toInternal(point.Y), toInternal(point.Z))),
            UV point => context.Encode(new UV(toInternal(point.U), toInternal(point.V))),
            string text => ValueNode.FromString(text),
            IEnumerable map when IsMap(map) => MapOver(EntriesOf(map), e => Key(context, e.Key), e => Encode(e.Value)),
            IEnumerable list => ValueNode.FromList(list.Cast<object?>().Select(i => Guarded(() => Encode(i))).ToList(), ordered: true),
            _ => context.Encode(stored)
        };
    }

    /// <summary>
    /// The unit to ask for: one that is the unit of the API for the quantity, so that nothing is converted, or else
    /// the first by name. Which one it is does not show in the capture.
    /// </summary>
    private static ForgeTypeId Unit(ForgeTypeId spec)
    {
        if (!UnitUtils.IsMeasurableSpec(spec))
            return UnitTypeId.Custom;

        var units = UnitUtils.GetValidUnits(spec).OrderBy(u => u.TypeId, StringComparer.Ordinal).ToList();
        return units.Find(u => UnitUtils.ConvertToInternalUnits(0, u) == 0 && UnitUtils.ConvertToInternalUnits(1, u) == 1) ?? units[0];
    }

    private static ValueNode SubEntity(CaptureContext context, Entity entity, Field field)
    {
        // An entity that nobody set has no schema.
        if (!entity.IsValid())
            return ValueNode.Null();

        var schema = entity.Schema;
        var members = Members((nameof(Entity.Schema), Named(schema)));
        if (field.SubEntityReadAccessGranted() && schema.ReadAccessGranted())
            members[nameof(Entity.Get)] = Guarded(() => Fields(context, entity, schema));
        GC.KeepAlive(schema);
        GC.KeepAlive(entity);
        return ValueNode.FromObject(typeof(Entity).FullName!, members);
    }

    private static string Key(CaptureContext context, object key) => key switch
    {
        ElementId id => context.KeyOf(id),
        Enum name => EnumNames.Canonical(name),
        _ => Convert.ToString(key, CultureInfo.InvariantCulture) ?? ""
    };
}
