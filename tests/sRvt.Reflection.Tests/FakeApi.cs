// Classes of elements for CollectorQueryTests and CaptureChoicesTests, in namespaces as those of the Revit API are.
namespace sRvt.Reflection.Tests.FakeApi
{
    internal class Element;

    internal class Wall : Element;

    internal sealed class CurtainWall : Wall;

    internal sealed class WallType : Element;

    internal sealed class ProjectInfo : Element;
}

namespace sRvt.Reflection.Tests.FakeApi.Other
{
    internal sealed class Pipe : Element;
}

namespace sRvt.Reflection.Tests.FakeApi.Another
{
    internal sealed class Pipe : Element;
}
