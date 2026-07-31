using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

// System.Windows.Forms.View collides with Autodesk.Revit.DB.View under UseWindowsForms.
using View = Autodesk.Revit.DB.View;
using Control = Autodesk.Revit.DB.Control;

namespace sRfa.Addin.Dev;

/// <summary>
/// Compile-time probe for API facts (member reachability, property settability) the reference
/// documentation cannot settle. Never executed — a clean build is the result.
/// </summary>
internal static class ApiSurfaceProbe
{
    /// <summary>
    /// Does <c>doc.FamilyCreate</c> reach the <c>ItemFactoryBase</c> members? Gates dimensions,
    /// reference planes and nested families.
    /// </summary>
    public static void FactoryReachability(
        Document doc, View view, XYZ a, XYZ b, XYZ c, Reference r1, Reference r2,
        Curve curve, SketchPlane sketchPlane, FamilySymbol symbol, Line line, ReferenceArray refs,
        CurveArrArray profile)
    {
        ReferencePlane plane = doc.FamilyCreate.NewReferencePlane(a, b, c, view);
        ReferencePlane plane2 = doc.FamilyCreate.NewReferencePlane2(a, b, c, view);
        Dimension alignment = doc.FamilyCreate.NewAlignment(view, r1, r2);
        ModelCurve modelCurve = doc.FamilyCreate.NewModelCurve(curve, sketchPlane);
        FamilyInstance instance = doc.FamilyCreate.NewFamilyInstance(a, symbol, StructuralType.NonStructural);

        // Control group: FamilyItemFactory members expected to be reachable.
        Extrusion extrusion = doc.FamilyCreate.NewExtrusion(true, profile, sketchPlane, 1.0);
        Dimension dimension = doc.FamilyCreate.NewLinearDimension(view, line, refs);

        Sink(plane, plane2, alignment, modelCurve, instance, extrusion, dimension);
    }

    /// <summary>Settability of properties flagged as unverified: FamilyLabel, IsLocked, AreSegmentsEqual, Name.</summary>
    public static void Settability(Dimension dimension, ReferencePlane plane, FamilyParameter parameter)
    {
        dimension.FamilyLabel = parameter;
        dimension.IsLocked = true;
        dimension.AreSegmentsEqual = true;
        plane.Name = "probe";
    }

    /// <summary>Confirms the shared-parameter GUID setter and creation path.</summary>
    public static void SharedParameterIdentity(
        Document doc, ExternalDefinitionCreationOptions options, ExternalDefinition definition,
        System.Guid guid)
    {
        options.GUID = guid;
        SharedParameterElement element = SharedParameterElement.Create(doc, definition);
        Sink(element);
    }

    /// <summary>Members needed to restore family-parameter ordering.</summary>
    public static void ParameterOrdering(
        FamilyManager manager, System.Collections.Generic.IList<FamilyParameter> ordered,
        FamilyParameter parameter)
    {
        manager.ReorderParameters(ordered);
        manager.SetFormula(parameter, "1");
        manager.MakeReporting(parameter);
        manager.MakeNonReporting(parameter);
    }

    /// <summary>Size lookup table read and write members (<c>FamilySizeTableManager</c>).</summary>
    public static void SizeTables(Document doc, ElementId familyId, FamilySizeTableErrorInfo errorInfo)
    {
        FamilySizeTableManager manager = FamilySizeTableManager.GetFamilySizeTableManager(doc, familyId);

        int count = manager.NumberOfSizeTables;
        System.Collections.Generic.IList<string> names = manager.GetAllSizeTableNames();
        bool has = manager.HasSizeTable("LookupTable");
        FamilySizeTable table = manager.GetSizeTable("LookupTable");

        int rows = table.NumberOfRows;
        int columns = table.NumberOfColumns;
        // GetColumnHeader returns a typed column carrying spec and unit, not just a string.
        FamilySizeTableColumn column = table.GetColumnHeader(0);
        string header = column.Name;
        ForgeTypeId columnSpec = column.GetSpecTypeId();
        ForgeTypeId columnUnit = column.GetUnitTypeId();
        string cell = table.AsValueString(0, 0);
        Sink(columnSpec, columnUnit);

        FamilySizeTableManager.CreateFamilySizeTableManager(doc, familyId);
        manager.ExportSizeTable("LookupTable", @"C:\probe\out.csv");
        manager.ImportSizeTable(doc, @"C:\probe\in.csv", errorInfo);
        manager.RemoveSizeTable("LookupTable");

        Sink(count, names, has, rows, columns, header, cell);
    }

    /// <summary>Family-level settings living on <c>doc.OwnerFamily</c> rather than on any element.</summary>
    public static void FamilySettings(Document doc)
    {
        Family family = doc.OwnerFamily;

        FamilyPlacementType placement = family.FamilyPlacementType;
        bool inPlace = family.IsInPlace;
        Category category = family.FamilyCategory;
        ElementId categoryId = family.FamilyCategoryId;
        System.Collections.Generic.ISet<ElementId> symbolIds = family.GetFamilySymbolIds();

        System.Collections.Generic.IList<Parameter> parameters = family.GetOrderedParameters();

        Sink(placement, inPlace, category, categoryId, symbolIds, parameters);
    }

    /// <summary>Subcategory (<c>GraphicsStyle</c>) creation and line-weight/pattern read and write members.</summary>
    public static void Subcategories(Document doc, Category parent, ElementId patternId)
    {
        CategoryNameMap children = parent.SubCategories;

        GraphicsStyle style = parent.GetGraphicsStyle(GraphicsStyleType.Projection);
        int weight = parent.GetLineWeight(GraphicsStyleType.Projection) ?? 1;
        ElementId linePattern = parent.GetLinePatternId(GraphicsStyleType.Projection);

        parent.SetLineWeight(weight, GraphicsStyleType.Projection);
        parent.SetLinePatternId(patternId, GraphicsStyleType.Projection);

        Category created = doc.Settings.Categories.NewSubcategory(parent, "probe");

        Sink(children, style, linePattern, created);
    }

    /// <summary>Per-element visibility (detail level, view orientation) on forms and symbolic curves.</summary>
    public static void Visibility(GenericForm form, SymbolicCurve curve, FamilyElementVisibility visibility)
    {
        FamilyElementVisibility fromForm = form.GetVisibility();
        form.SetVisibility(visibility);

        FamilyElementVisibility fromCurve = curve.GetVisibility();
        curve.SetVisibility(visibility);

        bool coarse = visibility.IsShownInCoarse;
        bool medium = visibility.IsShownInMedium;
        bool fine = visibility.IsShownInFine;
        bool planCut = visibility.IsShownInPlanRCPCut;
        bool topBottom = visibility.IsShownInTopBottom;
        bool frontBack = visibility.IsShownInFrontBack;
        bool leftRight = visibility.IsShownInLeftRight;

        bool solid = form.IsSolid;
        bool visible = form.Visible;

        Sink(fromForm, fromCurve, coarse, medium, fine, planCut, topBottom, frontBack, leftRight,
            solid, visible);
    }

    /// <summary>Creation arguments for controls, symbolic curves, model text, and openings.</summary>
    public static void AuthoredElements(
        Document doc, View view, XYZ point, SketchPlane sketchPlane, Curve curve,
        ModelTextType textType, Element host, CurveArray profile)
    {
        Control control = doc.FamilyCreate.NewControl(ControlShape.HorizontalArrow, view, point);
        SymbolicCurve symbolic = doc.FamilyCreate.NewSymbolicCurve(curve, sketchPlane);
        ModelText text = doc.FamilyCreate.NewModelText(
            "probe", textType, sketchPlane, point, HorizontalAlign.Left, 1.0);
        Opening opening = doc.FamilyCreate.NewOpening(host, profile);

        Sink(control, symbolic, text, opening);
    }

    /// <summary>
    /// Sweep/swept-blend profile construction (<c>Creation.Application.NewCurveLoopsProfile</c>), plus
    /// detail lines, model lines, filled regions, and text notes.
    /// </summary>
    public static void PromotedFacets(
        Document doc, Autodesk.Revit.Creation.Application create, View view, Curve curve,
        SketchPlane sketchPlane, CurveArray curves, CurveArrArray loops, ElementId typeId,
        System.Collections.Generic.IList<CurveLoop> boundary, XYZ point, ElementId lineStyleId)
    {
        SweepProfile profile = create.NewCurveLoopsProfile(loops);
        Sweep sweep = doc.FamilyCreate.NewSweep(true, curves, sketchPlane, profile, 0, ProfilePlaneLocation.Start);
        SweptBlend sweptBlend = doc.FamilyCreate.NewSweptBlend(true, curve, sketchPlane, profile, profile);

        ModelCurve modelCurve = doc.FamilyCreate.NewModelCurve(curve, sketchPlane);
        ModelCurveArray modelCurves = doc.FamilyCreate.NewModelCurveArray(curves, sketchPlane);
        DetailCurve detailCurve = doc.FamilyCreate.NewDetailCurve(view, curve);
        DetailCurveArray detailCurves = doc.FamilyCreate.NewDetailCurveArray(view, curves);

        FilledRegion region = FilledRegion.Create(doc, typeId, view.Id, boundary);
        System.Collections.Generic.IList<CurveLoop> readBack = region.GetBoundaries();
        region.SetLineStyleId(lineStyleId);
        System.Collections.Generic.ICollection<ElementId> styles =
            FilledRegion.GetValidLineStyleIdsForFilledRegion(doc);

        TextNote note = TextNote.Create(doc, view.Id, point, "probe", typeId);

        Sink(sweep, sweptBlend, modelCurve, modelCurves, detailCurve, detailCurves, region, readBack,
            styles, note);
    }

    /// <summary>
    /// Confirms <c>CurveElement</c> as the common base for ModelLine/ModelArc/DetailLine/DetailArc/
    /// SymbolicCurve, and reads their geometry, sketch plane, and line style.
    /// </summary>
    public static void CurveReadSurface(Element element, CurveElement curveElement, Arc arc, Line line)
    {
        CurveElement fromModel = (ModelCurve)element;
        CurveElement fromDetail = (DetailCurve)element;
        CurveElement fromSymbolic = (SymbolicCurve)element;

        ModelCurve modelLine = (ModelLine)element;
        ModelCurve modelArc = (ModelArc)element;
        DetailCurve detailLine = (DetailLine)element;
        DetailCurve detailArc = (DetailArc)element;

        Curve geometry = curveElement.GeometryCurve;
        SketchPlane sketchPlane = curveElement.SketchPlane;
        // LineStyle is typed as Element; the subcategory a rebuild must restore.
        GraphicsStyle? style = curveElement.LineStyle as GraphicsStyle;

        bool bound = geometry.IsBound;
        XYZ start = geometry.GetEndPoint(0);
        double length = geometry.Length;
        Plane plane = sketchPlane.GetPlane();
        XYZ origin = plane.Origin;
        XYZ normal = plane.Normal;

        XYZ centre = arc.Center;
        double radius = arc.Radius;
        XYZ xAxis = arc.XDirection;
        XYZ yAxis = arc.YDirection;

        Line rebuiltLine = Line.CreateBound(start, start);
        Arc rebuiltArc = Arc.Create(centre, radius, 0.0, 1.0, xAxis, yAxis);

        Sink(fromModel, fromDetail, fromSymbolic, modelLine, modelArc, detailLine, detailArc,
            geometry, sketchPlane, style!, bound, start, length, origin, normal, centre, radius,
            rebuiltLine, rebuiltArc, line);
    }

    /// <summary>
    /// Dimension facets plus segments and references, family settings not covered by
    /// <see cref="FamilySettings"/>, the <c>FamilySizeTable</c> member <see cref="SizeTables"/> did
    /// not prove, <c>GenericForm.Subcategory</c>'s static type, text notes, and the filled-region
    /// boundary round trip.
    /// </summary>
    public static void Phase3ReadSurface(
        Document doc, Dimension dimension, FamilySizeTable table, GenericForm form, TextNote note,
        FilledRegion region)
    {
        // Dimension.Value is double? (confirmed via CS0266 against a bare double); AreSegmentsEqual is a plain bool.
        double? value = dimension.Value;
        string valueString = dimension.ValueString;
        int numberOfSegments = dimension.NumberOfSegments;
        bool hasOneSegment = dimension.HasOneSegment();
        DimensionSegmentArray segments = dimension.Segments;
        ReferenceArray references = dimension.References;
        Curve curve = dimension.Curve;
        DimensionShape shape = dimension.DimensionShape;
        DimensionType dimensionType = dimension.DimensionType;
        FamilyParameter familyLabel = dimension.FamilyLabel;
        bool isLocked = dimension.IsLocked;
        bool areSegmentsEqual = dimension.AreSegmentsEqual;
        bool areReferencesAvailable = dimension.AreReferencesAvailable;
        XYZ origin = dimension.Origin;
        string name = dimension.Name;
        string prefix = dimension.Prefix;
        string suffix = dimension.Suffix;
        string above = dimension.Above;
        string below = dimension.Below;
        string valueOverride = dimension.ValueOverride;

        DimensionStyleType styleType = dimensionType.StyleType;

        // FamilyLabel is a FamilyParameter; its Definition carries the name.
        string familyLabelName = familyLabel.Definition.Name;

        Sink(value!, valueString, numberOfSegments, hasOneSegment, curve, shape, dimensionType,
            isLocked, areSegmentsEqual, areReferencesAvailable, origin, name, prefix, suffix, above,
            below, valueOverride, styleType, familyLabelName);

        foreach (DimensionSegment segment in segments)
        {
            double? segmentValue = segment.Value;
            string segmentValueString = segment.ValueString;
            bool segmentLocked = segment.IsLocked;
            XYZ segmentOrigin = segment.Origin;
            Sink(segmentValue!, segmentValueString, segmentLocked, segmentOrigin);
        }

        // dimension.References is a ReferenceArray, not an IList<Reference>.
        foreach (Reference reference in references)
        {
            ElementId referenceElementId = reference.ElementId;
            ElementReferenceType referenceType = reference.ElementReferenceType;
            string stable = reference.ConvertToStableRepresentation(doc);
            Sink(referenceElementId, referenceType, stable);
        }

        Family family = doc.OwnerFamily;
        FamilyPlacementType placement = family.FamilyPlacementType;
        bool inPlace = family.IsInPlace;
        bool isParametric = family.IsParametric;
        bool isCurtainPanel = family.IsCurtainPanelFamily;
        bool isConceptualMass = family.IsConceptualMassFamily;
        System.Collections.Generic.IList<Parameter> orderedParameters = family.GetOrderedParameters();
        string familyUniqueId = family.UniqueId;
        string familyName = family.Name;
        Sink(placement, inPlace, isParametric, isCurtainPanel, isConceptualMass, orderedParameters,
            familyUniqueId, familyName);

        bool validColumn = table.IsValidColumnIndex(0);
        Sink(validColumn);

        bool solid = form.IsSolid;
        bool visible = form.Visible;
        string formName = form.Name;
        Category subcategory = form.Subcategory;
        Sink(solid, visible, formName, subcategory);

        string text = note.Text;
        XYZ coord = note.Coord;
        double width = note.Width;
        double height = note.Height;
        HorizontalTextAlignment horizontal = note.HorizontalAlignment;
        VerticalTextAlignment vertical = note.VerticalAlignment;
        XYZ baseDirection = note.BaseDirection;
        XYZ upDirection = note.UpDirection;
        bool keepReadable = note.KeepRotatedTextReadable;
        TextNoteType noteType = note.TextNoteType;
        int leaderCount = note.LeaderCount;
        string noteTypeName = noteType.Name;
        Sink(text, coord, width, height, horizontal, vertical, baseDirection, upDirection,
            keepReadable, noteType, leaderCount, noteTypeName);

        // NumberOfCurves is a method, not a property.
        bool masking = region.IsMasking;
        ElementId typeId = region.GetTypeId();
        System.Collections.Generic.IList<CurveLoop> boundaries = region.GetBoundaries();
        Parameter lineStyleParameter = region.get_Parameter(BuiltInParameter.BUILDING_CURVE_GSTYLE);
        Sink(masking, typeId, lineStyleParameter);

        foreach (CurveLoop loop in boundaries)
        {
            int curveCount = loop.NumberOfCurves();
            Sink(curveCount);

            foreach (Curve boundaryCurve in loop)
            {
                double boundaryLength = boundaryCurve.Length;
                Sink(boundaryLength);
            }
        }
    }

    /// <summary>Consumes probe results so nothing reads as an unused local. Never called.</summary>
    private static void Sink(params object[] values)
    {
    }
}
