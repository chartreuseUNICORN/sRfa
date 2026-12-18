namespace sRvt.Cli;

/// <summary>
/// Structural checks over a loaded <see cref="FamilyReference"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>What "valid" means here.</b> docs/PLAN.md names a <c>validate</c> verb but does not define
/// it, so the definition is this: the document parsed, it declares a schema this library knows,
/// and its internal cross-references hold. That last part is the only interesting one — a family
/// file is a small graph, and the failure worth catching is a type quoting a parameter that no
/// longer has a definition, which no amount of JSON schema validation would find. Recorded geometry
/// is checked as in a project capture.
/// </para>
/// <para>
/// <b>What it deliberately does not check.</b> Nothing here is a completeness requirement. A
/// capture with no parameters, no types or no elements is valid — <c>GA_RefLoc_R22</c> and
/// <c>GA_Target_R22</c> in the test goldens are real families with zero parameters. Absent data
/// means "the capture did not record this", which the model documents as meaningful, so treating
/// emptiness as an error would fail honest files.
/// </para>
/// </remarks>
internal static class Validator
{
    public static List<string> Validate(FamilyReference family)
    {
        var problems = new List<string>();

        if (family.SchemaVersion != SchemaVersions.Current)
        {
            problems.Add(
                $"schemaVersion is {family.SchemaVersion}, expected {SchemaVersions.Current}. "
                + "A reader should have promoted this on load, so reaching here means the model was "
                + "built by hand.");
        }

        if (string.IsNullOrWhiteSpace(family.FamilyName))
            problems.Add("familyName is missing or blank.");

        // CapturedUtc must be UTC or the same family captured in two time zones serializes to
        // different bytes - the exact failure the canonical format exists to prevent.
        if (family.CapturedUtc.HasValue && family.CapturedUtc.Value.Kind != DateTimeKind.Utc)
        {
            problems.Add(
                $"capturedUtc has Kind={family.CapturedUtc.Value.Kind}, expected Utc. A local-kind "
                + "value serializes with an offset instead of 'Z'.");
        }

        var parameterNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (ParameterDef parameter in family.Parameters)
        {
            if (string.IsNullOrEmpty(parameter.Name))
            {
                problems.Add("a parameter definition has no name.");
                continue;
            }
            if (!parameterNames.Add(parameter.Name!))
                problems.Add($"duplicate parameter definition: '{parameter.Name}'.");
        }

        // The cross-reference that matters: every per-type value must name a declared parameter.
        foreach (FamilyTypeSnapshot type in family.Types)
        {
            foreach (string key in type.Values.Keys)
            {
                if (!parameterNames.Contains(key))
                {
                    problems.Add(
                        $"type '{type.Name}' has a value for '{key}', which has no parameter definition.");
                }
            }
        }

        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (FamilyTypeSnapshot type in family.Types)
        {
            if (string.IsNullOrEmpty(type.Name))
            {
                problems.Add("a family type has no name.");
                continue;
            }
            if (!typeNames.Add(type.Name!))
                problems.Add($"duplicate family type: '{type.Name}'.");
        }

        // Element identity: duplicates break the diff engine's UniqueId matching pass, which pairs
        // the FIRST match and would silently mispair the rest.
        var elementIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (ElementSnapshot element in family.Elements)
        {
            if (string.IsNullOrEmpty(element.UniqueId)) continue; // absent identity is allowed
            if (!elementIds.Add(element.UniqueId!))
                problems.Add($"duplicate element uniqueId: '{element.UniqueId}'.");
        }

        // A member without geometry is drawn by the combination that lists it, so a reader has to be
        // able to follow the list.
        foreach (ElementSnapshot element in family.Elements)
        {
            if (element.Members is null) continue;

            var members = new HashSet<string>(StringComparer.Ordinal);
            foreach (string member in element.Members)
            {
                if (!members.Add(member))
                    problems.Add($"element '{element.UniqueId}' lists member '{member}' twice.");
                else if (member == element.UniqueId)
                    problems.Add($"element '{element.UniqueId}' lists itself as a member.");
                else if (member is null || !elementIds.Contains(member))
                    problems.Add($"element '{element.UniqueId}' lists member '{member}', which is not among the elements.");
            }
        }

        foreach (DimensionSnapshot dimension in family.Dimensions)
        {
            if (dimension.Endpoints.Count == 0)
            {
                problems.Add(
                    $"dimension '{dimension.UniqueId}' has no endpoints, so it constrains nothing.");
                continue;
            }

            foreach (RelationEndpoint endpoint in dimension.Endpoints)
            {
                bool hasIdentity =
                    !string.IsNullOrEmpty(endpoint.StableReference) ||
                    !string.IsNullOrEmpty(endpoint.ElementUniqueId);

                if (!hasIdentity)
                {
                    problems.Add(
                        $"dimension '{dimension.UniqueId}' has an endpoint with neither a stable "
                        + "reference nor an element uniqueId, so it can never be matched.");
                }
            }
        }

        problems.AddRange(DocumentCaptureValidator.ValidateGeometry(family));
        return problems;
    }
}
