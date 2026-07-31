namespace sRfa.Cli;

/// <summary>Structural checks over a loaded <see cref="FamilyReference"/>.</summary>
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

        // A non-UTC CapturedUtc serializes with an offset instead of 'Z', breaking byte identity.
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

        return problems;
    }
}
