// sRvt: stands in for upstream's JetBrains.Annotations.Sources package, which LookupEngine pulls in
// as a global source-only reference. Only the three attributes the vendored files use are declared,
// internal, with no behaviour: they are IDE hints and nothing reads them at runtime. Keeping the
// names means the vendored files stay byte-comparable with upstream on these lines.

// ReSharper disable once CheckNamespace
namespace JetBrains.Annotations;

[AttributeUsage(AttributeTargets.All, Inherited = false)]
internal sealed class PublicAPIAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = true)]
internal sealed class PureAttribute : Attribute;

[AttributeUsage(AttributeTargets.All, Inherited = true)]
internal sealed class UsedImplicitlyAttribute : Attribute;
