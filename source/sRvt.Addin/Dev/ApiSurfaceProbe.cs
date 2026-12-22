using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

// System.Windows.Forms.View collides with Autodesk.Revit.DB.View because the project sets
// UseWindowsForms. Same trap as the TaskDialog ambiguity recorded in docs\PLAN.md, and it bites on
// every configuration here rather than only on net8 - View exists in WinForms on both frameworks.
using View = Autodesk.Revit.DB.View;
using Control = Autodesk.Revit.DB.Control;

namespace sRvt.Addin.Dev;

/// <summary>
/// Compile-time probe for API facts the reference documentation cannot settle. <b>Nothing here is
/// ever executed</b> — the compiler is the instrument, and a clean build IS the result.
/// </summary>
/// <remarks>
/// <para>
/// Two classes of question end up here. First, <b>reachability</b>: the generated API reference is
/// built from Revit's XML documentation, which carries no inheritance data, so it cannot say whether
/// <see cref="Document.FamilyCreate"/> reaches <c>ItemFactoryBase</c>. That single unknown decides
/// whether reference planes, alignments, nested instances and model curves can be created inside a
/// family document at all. Second, <b>settability</b>: the reference lists properties as bare
/// <c>P:</c> entries with no get/set marker, so a property that looks capturable may have no setter.
/// </para>
/// <para>
/// Both are answered by writing the call and building. A member that does not exist, or a property
/// with no setter, is a compile error naming the exact member — which is the measurement. This is the
/// same technique that settled FamilyDiff's <c>GetSpecTypeId</c> guard: compile against each
/// release's own reference assemblies and let the build report the truth.
/// </para>
/// <para>
/// Deliberately never invoked, and it opens no transaction. Executing any of this would mutate the
/// user's open family; the whole point is to learn the API surface without touching a document.
/// </para>
/// </remarks>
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
        // ItemFactoryBase members - reachability is the open question.
        ReferencePlane plane = doc.FamilyCreate.NewReferencePlane(a, b, c, view);
        ReferencePlane plane2 = doc.FamilyCreate.NewReferencePlane2(a, b, c, view);
        Dimension alignment = doc.FamilyCreate.NewAlignment(view, r1, r2);
        ModelCurve modelCurve = doc.FamilyCreate.NewModelCurve(curve, sketchPlane);
        FamilyInstance instance = doc.FamilyCreate.NewFamilyInstance(a, symbol, StructuralType.NonStructural);

        // FamilyItemFactory members - expected to be reachable; included as the control group. If
        // these compile and the block above does not, the inheritance question is answered negatively.
        Extrusion extrusion = doc.FamilyCreate.NewExtrusion(true, profile, sketchPlane, 1.0);
        Dimension dimension = doc.FamilyCreate.NewLinearDimension(view, line, refs);

        Sink(plane, plane2, alignment, modelCurve, instance, extrusion, dimension);
    }

    /// <summary>
    /// Settability of the four properties the research flagged as unverified. If
    /// <c>Dimension.FamilyLabel</c> has no setter, dimension labelling is capture-only and area 4
    /// falls from PARTIAL to CAPTURE-ONLY — so this is the highest-value line in the file.
    /// </summary>
    public static void Settability(Dimension dimension, ReferencePlane plane, FamilyParameter parameter)
    {
        dimension.FamilyLabel = parameter;
        dimension.IsLocked = true;
        dimension.AreSegmentsEqual = true;
        plane.Name = "probe";
    }

    /// <summary>
    /// Shared parameters are the one area where a captured identity can be forced back. Confirms the
    /// GUID setter and the creation path exist as the reference describes them.
    /// </summary>
    public static void SharedParameterIdentity(
        Document doc, ExternalDefinitionCreationOptions options, ExternalDefinition definition,
        System.Guid guid)
    {
        options.GUID = guid;
        SharedParameterElement element = SharedParameterElement.Create(doc, definition);
        Sink(element);
    }

    /// <summary>
    /// Parameter ordering: the members needed to restore the sequence
    /// <c>FamilyDocumentReader</c> currently discards by sorting on name.
    /// </summary>
    public static void ParameterOrdering(
        FamilyManager manager, System.Collections.Generic.IList<FamilyParameter> ordered,
        FamilyParameter parameter)
    {
        manager.ReorderParameters(ordered);
        manager.SetFormula(parameter, "1");
        manager.MakeReporting(parameter);
        manager.MakeNonReporting(parameter);
    }

    /// <summary>
    /// Size lookup tables — a facet nothing in the schema knows exists, and this family depends on
    /// it. Eleven of its parameters carry formulas of the form
    /// <c>size_lookup(LookupTableName, "H", 18", InletSize)</c>, which read a CSV table embedded in
    /// the family. Without the table those formulas resolve against nothing, so a rebuild would
    /// produce a family whose dimensions silently collapse to their defaults.
    /// </summary>
    public static void SizeTables(Document doc, ElementId familyId, FamilySizeTableErrorInfo errorInfo)
    {
        FamilySizeTableManager manager = FamilySizeTableManager.GetFamilySizeTableManager(doc, familyId);

        int count = manager.NumberOfSizeTables;
        System.Collections.Generic.IList<string> names = manager.GetAllSizeTableNames();
        bool has = manager.HasSizeTable("LookupTable");
        FamilySizeTable table = manager.GetSizeTable("LookupTable");

        // Cell-level read: the table can be reconstructed value by value rather than only via CSV.
        int rows = table.NumberOfRows;
        int columns = table.NumberOfColumns;
        // GetColumnHeader returns a typed column, not a string - so a captured table carries the
        // spec and unit of each column, not just its text. That is what makes a re-imported table
        // mean the same thing rather than merely look the same.
        FamilySizeTableColumn column = table.GetColumnHeader(0);
        string header = column.Name;
        ForgeTypeId columnSpec = column.GetSpecTypeId();
        ForgeTypeId columnUnit = column.GetUnitTypeId();
        string cell = table.AsValueString(0, 0);
        Sink(columnSpec, columnUnit);

        // Write path.
        FamilySizeTableManager.CreateFamilySizeTableManager(doc, familyId);
        manager.ExportSizeTable("LookupTable", @"C:\probe\out.csv");
        manager.ImportSizeTable(doc, @"C:\probe\in.csv", errorInfo);
        manager.RemoveSizeTable("LookupTable");

        Sink(count, names, has, rows, columns, header, cell);
    }

    /// <summary>
    /// Family-level settings. These live on <c>doc.OwnerFamily</c> rather than on any element, and
    /// they decide how the family behaves once loaded — work-plane-based, always-vertical, shared,
    /// room-calculation-point, part type, placement type. None of it is in the schema, and a family
    /// rebuilt without it loads and then misbehaves in ways no parameter diff would explain.
    /// </summary>
    public static void FamilySettings(Document doc)
    {
        Family family = doc.OwnerFamily;

        FamilyPlacementType placement = family.FamilyPlacementType;
        bool inPlace = family.IsInPlace;
        Category category = family.FamilyCategory;
        ElementId categoryId = family.FamilyCategoryId;
        System.Collections.Generic.ISet<ElementId> symbolIds = family.GetFamilySymbolIds();

        // The behavioural flags are ordinary parameters on the Family element.
        System.Collections.Generic.IList<Parameter> parameters = family.GetOrderedParameters();

        Sink(placement, inPlace, category, categoryId, symbolIds, parameters);
    }

    /// <summary>
    /// Subcategories: the 1,442 <c>GraphicsStyle</c> elements the census found are mostly template
    /// furniture, but the handful an author creates carry line weight, colour, line pattern and
    /// material, and every piece of geometry points at one. Losing them means a rebuilt family draws
    /// with the wrong pens.
    /// </summary>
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

    /// <summary>
    /// Per-element visibility: detail level and view orientation, set per form and per symbolic
    /// curve. Authors spend real effort on this and it is invisible to a parameter-only capture.
    /// </summary>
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

    /// <summary>
    /// The remaining author-created element kinds the census found: flip controls, symbolic curves,
    /// model text and openings. All are <c>FamilyItemFactory</c> members, so reachability is not in
    /// question — the point is confirming the exact creation arguments each demands.
    /// </summary>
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
    /// The facets the library sweep promoted, and the one it corrected.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The correction.</b> docs\CAPTURE-PLAN.md recorded that <c>SweepProfile</c> has no
    /// construction member anywhere in the references, and warned that sweeps might be uncreatable
    /// even with full geometry in the schema. It does have one — <c>NewCurveLoopsProfile</c>, on
    /// <c>Creation.Application</c> rather than on any sweep-related type, which is why searching
    /// around <c>SweepProfile</c> missed it. Whether the returned <c>CurveLoopsProfile</c> actually
    /// satisfies the <c>SweepProfile</c> parameter is precisely the inheritance question the XML
    /// reference cannot answer, so it is settled here by compiling the call. Sweeps appear in 39.7%
    /// of model families, so this is no longer a footnote.
    /// </para>
    /// <para>
    /// <b>The promotions.</b> Detail lines, model lines, filled regions and text notes are absent
    /// from the plan entirely, yet the sweep found them in roughly half the library — plain 2D
    /// linework is in twice as many families as extrusions. They need only curve POCOs rather than
    /// solid geometry, so if these calls compile they can ship long before the geometry phase.
    /// </para>
    /// </remarks>
    public static void PromotedFacets(
        Document doc, Autodesk.Revit.Creation.Application create, View view, Curve curve,
        SketchPlane sketchPlane, CurveArray curves, CurveArrArray loops, ElementId typeId,
        System.Collections.Generic.IList<CurveLoop> boundary, XYZ point, ElementId lineStyleId)
    {
        // Sweeps: does a CurveLoopsProfile satisfy the SweepProfile parameter?
        SweepProfile profile = create.NewCurveLoopsProfile(loops);
        Sweep sweep = doc.FamilyCreate.NewSweep(true, curves, sketchPlane, profile, 0, ProfilePlaneLocation.Start);
        SweptBlend sweptBlend = doc.FamilyCreate.NewSweptBlend(true, curve, sketchPlane, profile, profile);

        // Linework - ItemFactoryBase members, so reachable if FactoryReachability compiles.
        ModelCurve modelCurve = doc.FamilyCreate.NewModelCurve(curve, sketchPlane);
        ModelCurveArray modelCurves = doc.FamilyCreate.NewModelCurveArray(curves, sketchPlane);
        DetailCurve detailCurve = doc.FamilyCreate.NewDetailCurve(view, curve);
        DetailCurveArray detailCurves = doc.FamilyCreate.NewDetailCurveArray(view, curves);

        // Filled regions: create, read the boundary back, and restyle - the full round trip.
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
    /// Phase 2's read surface. The census found five curve classes that matter — ModelLine (2,179
    /// families), ModelArc (1,254), DetailLine (939), SymbolicCurve (680), DetailArc (428) — plus a
    /// thin tail of ellipses and splines (25 families total). The open question is whether one
    /// collector and one code path serve all of them, which is an inheritance question the XML
    /// reference cannot answer.
    /// </summary>
    public static void CurveReadSurface(Element element, CurveElement curveElement, Arc arc, Line line)
    {
        // Is CurveElement the common base? If these three assignments compile, one
        // OfClass(typeof(CurveElement)) collector reaches every kind the census found.
        CurveElement fromModel = (ModelCurve)element;
        CurveElement fromDetail = (DetailCurve)element;
        CurveElement fromSymbolic = (SymbolicCurve)element;

        // And do ModelLine / ModelArc / DetailLine / DetailArc sit under those two bases?
        ModelCurve modelLine = (ModelLine)element;
        ModelCurve modelArc = (ModelArc)element;
        DetailCurve detailLine = (DetailLine)element;
        DetailCurve detailArc = (DetailArc)element;

        // The geometry, and the sketch plane a rebuild needs to place it on.
        Curve geometry = curveElement.GeometryCurve;
        SketchPlane sketchPlane = curveElement.SketchPlane;
        // LineStyle is typed as Element and is the subcategory a rebuild must restore.
        GraphicsStyle? style = curveElement.LineStyle as GraphicsStyle;

        bool bound = geometry.IsBound;
        XYZ start = geometry.GetEndPoint(0);
        double length = geometry.Length;
        Plane plane = sketchPlane.GetPlane();
        XYZ origin = plane.Origin;
        XYZ normal = plane.Normal;

        // Arc-specific: enough to call Arc.Create on the way back.
        XYZ centre = arc.Center;
        double radius = arc.Radius;
        XYZ xAxis = arc.XDirection;
        XYZ yAxis = arc.YDirection;

        // Rebuild path.
        Line rebuiltLine = Line.CreateBound(start, start);
        Arc rebuiltArc = Arc.Create(centre, radius, 0.0, 1.0, xAxis, yAxis);

        Sink(fromModel, fromDetail, fromSymbolic, modelLine, modelArc, detailLine, detailArc,
            geometry, sketchPlane, style!, bound, start, length, origin, normal, centre, radius,
            rebuiltLine, rebuiltArc, line);
    }

    /// <summary>
    /// Phase 3's read surface: every dimension facet plus its segments and references, the family
    /// settings that still live only on <c>doc.OwnerFamily</c>, the one <c>FamilySizeTable</c>
    /// member <see cref="SizeTables"/> did not already prove, <c>GenericForm.Subcategory</c>'s
    /// static type, text notes, and the filled-region boundary round trip. Nothing here is executed
    /// - a clean build is the confirmation that every member below exists with the shape the
    /// reference implies.
    /// </summary>
    public static void Phase3ReadSurface(
        Document doc, Dimension dimension, FamilySizeTable table, GenericForm form, TextNote note,
        FilledRegion region)
    {
        // (a) Dimension: scalar facets. Value and AreSegmentsEqual are the two the research flagged
        // as maybe-nullable. Assigning to an explicitly nullable local cannot by itself settle that
        // - T-to-T? is an implicit conversion, so it compiles either way - so each was additionally
        // checked against its bare, non-nullable type: `double valueProbe = dimension.Value;` fails
        // with CS0266 (Value is genuinely double?), while `bool areSegmentsEqualProbe =
        // dimension.AreSegmentsEqual;` compiles clean (AreSegmentsEqual is a plain bool, not
        // bool?), confirming the type below.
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

        // DimensionType.StyleType - confirms the enum is DimensionStyleType.
        DimensionStyleType styleType = dimensionType.StyleType;

        // FamilyLabel is a FamilyParameter, not a string - its Definition carries the name, same
        // path FamilyDocumentReader already uses for every other parameter.
        string familyLabelName = familyLabel.Definition.Name;

        Sink(value!, valueString, numberOfSegments, hasOneSegment, curve, shape, dimensionType,
            isLocked, areSegmentsEqual, areReferencesAvailable, origin, name, prefix, suffix, above,
            below, valueOverride, styleType, familyLabelName);

        // Segments: DimensionSegmentArray is one of the array-plus-iterator collections (same
        // family as ReferenceArray below), so a plain foreach reaches every DimensionSegment.
        foreach (DimensionSegment segment in segments)
        {
            double? segmentValue = segment.Value;
            string segmentValueString = segment.ValueString;
            bool segmentLocked = segment.IsLocked;
            XYZ segmentOrigin = segment.Origin;
            Sink(segmentValue!, segmentValueString, segmentLocked, segmentOrigin);
        }

        // (b) References: dimension.References is a ReferenceArray, not an IList<Reference> - this
        // foreach is the enumeration a rebuild would use to walk every geometric reference a
        // dimension is attached to.
        foreach (Reference reference in references)
        {
            ElementId referenceElementId = reference.ElementId;
            ElementReferenceType referenceType = reference.ElementReferenceType;
            string stable = reference.ConvertToStableRepresentation(doc);
            Sink(referenceElementId, referenceType, stable);
        }

        // (c) Family settings: doc.OwnerFamily, the same source FamilySettings reads from - these
        // are the members that method does not already cover.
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

        // (d) Size tables: IsValidColumnIndex is the one FamilySizeTable member SizeTables did not
        // already prove.
        bool validColumn = table.IsValidColumnIndex(0);
        Sink(validColumn);

        // (e) Forms: IsSolid/Visible/GetVisibility are already proven in Visibility. The open
        // question is Subcategory's static type - an explicitly-typed local either confirms
        // Category or the compiler names the real type.
        bool solid = form.IsSolid;
        bool visible = form.Visible;
        string formName = form.Name;
        Category subcategory = form.Subcategory;
        Sink(solid, visible, formName, subcategory);

        // (f) Text notes.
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

        // (g) Filled regions: boundaries round-trip into typed curve loops. NumberOfCurves is
        // listed as an M: in the reference rather than a P:, so it is a method, not a property.
        // BUILDING_CURVE_GSTYLE is confirmed present in the BuiltInParameter reference.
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

    /// <summary>
    /// Project-capture spike 0.3 and 0.4 (docs\PROJECT-CAPTURE-PLAN.md, Geometry Layers 2 and 3):
    /// the exact B-rep read side, the <c>BRepBuilder</c> write side, and the SAT exporter. Every
    /// member named in the plan's Layer 2 table is written out with an explicitly typed local, so a
    /// wrong return type is a compile error naming it, on each of R22-R26.
    /// </summary>
    public static void BRepReadWriteSurface(
        Document doc, Solid solid, Face face, Edge edge, Surface surface, Plane plane,
        CylindricalSurface cylinder, ConicalSurface cone, RevolvedSurface revolved, RuledSurface ruled,
        HermiteSurface hermite, Curve curve, XYZ point, ElementId viewId)
    {
        // (a) Read side: solid -> faces -> surface + orientation -> loops -> edges.
        double volume = solid.Volume;
        double area = solid.SurfaceArea;
        FaceArray faces = solid.Faces;
        EdgeArray solidEdges = solid.Edges;
        Surface faceSurface = face.GetSurface();
        bool matches = face.OrientationMatchesSurfaceOrientation;
        EdgeArrayArray loops = face.EdgeLoops;
        double faceArea = face.Area;
        Mesh mesh = face.Triangulate();
        Curve parametric = edge.AsCurve();
        Curve following = edge.AsCurveFollowingFace(face);
        bool flipped = edge.IsFlippedOnFace(face);
        bool surfaceOrientation = surface.OrientationMatchesParametricOrientation;
        Sink(volume, area, faces, solidEdges, faceSurface, matches, loops, faceArea, mesh, parametric,
            following, flipped, surfaceOrientation);

        // (b) Surface accessors, one block per kind the plan names.
        XYZ planeOrigin = plane.Origin;
        XYZ planeX = plane.XVec;
        XYZ planeY = plane.YVec;
        XYZ planeNormal = plane.Normal;
        Sink(planeOrigin, planeX, planeY, planeNormal);

        XYZ cylOrigin = cylinder.Origin;
        XYZ cylAxis = cylinder.Axis;
        XYZ cylX = cylinder.XDir;
        XYZ cylY = cylinder.YDir;
        double cylRadius = cylinder.Radius;
        Frame cylFrame = cylinder.GetFrameOfReference();
        Sink(cylOrigin, cylAxis, cylX, cylY, cylRadius, cylFrame);

        XYZ coneOrigin = cone.Origin;
        XYZ coneAxis = cone.Axis;
        XYZ coneX = cone.XDir;
        XYZ coneY = cone.YDir;
        double halfAngle = cone.HalfAngle;
        Frame coneFrame = cone.GetFrameOfReference();
        Sink(coneOrigin, coneAxis, coneX, coneY, halfAngle, coneFrame);

        XYZ revOrigin = revolved.Origin;
        XYZ revAxis = revolved.Axis;
        XYZ revX = revolved.XDir;
        XYZ revY = revolved.YDir;
        Curve profileLocal = revolved.GetProfileCurve();
        Curve profileWorld = revolved.GetProfileCurveInWorldCoordinates();
        Sink(revOrigin, revAxis, revX, revY, profileLocal, profileWorld);

        bool firstIsPoint = ruled.HasFirstProfilePoint();
        bool secondIsPoint = ruled.HasSecondProfilePoint();
        Curve firstCurve = ruled.GetFirstProfileCurve();
        Curve secondCurve = ruled.GetSecondProfileCurve();
        XYZ firstPoint = ruled.GetFirstProfilePoint();
        XYZ secondPoint = ruled.GetSecondProfilePoint();
        Sink(firstIsPoint, secondIsPoint, firstCurve, secondCurve, firstPoint, secondPoint);

        // HermiteSurface exposes no point/tangent accessors in the reference; its only exact read
        // path is the NURBS conversion (since 2021, so present on every configuration here).
        NurbsSurfaceData nurbs = ExportUtils.GetNurbsSurfaceDataForSurface(hermite);
        int degreeU = nurbs.DegreeU;
        int degreeV = nurbs.DegreeV;
        bool rational = nurbs.IsRational;
        bool reverse = nurbs.ReverseOrientation;
        System.Collections.Generic.IList<double> knotsU = nurbs.GetKnotsU();
        System.Collections.Generic.IList<double> knotsV = nurbs.GetKnotsV();
        System.Collections.Generic.IList<XYZ> controlPoints = nurbs.GetControlPoints();
        System.Collections.Generic.IList<double> weights = nurbs.GetWeights();
        Sink(degreeU, degreeV, rational, reverse, knotsU, knotsV, controlPoints, weights);

        // (c) Surface creation from captured data.
        Frame frame = new Frame(point, XYZ.BasisX, XYZ.BasisY, XYZ.BasisZ);
        Plane newPlane = Plane.Create(frame);
        CylindricalSurface newCylinder = CylindricalSurface.Create(frame, 1.0);
        ConicalSurface newCone = ConicalSurface.Create(frame, 0.5);
        Surface newRevolved = RevolvedSurface.Create(frame, curve);
        Surface newRuled = RuledSurface.Create(curve, curve);
        Surface newRuledToPoint = RuledSurface.Create(curve, point);
        Sink(newPlane, newCylinder, newCone, newRevolved, newRuled, newRuledToPoint);

        // (d) Write side.
        var builder = new BRepBuilder(BRepType.Solid);
        bool permitted = BRepBuilder.IsPermittedSurfaceType(surface); // static, per the compiler
        BRepBuilderSurfaceGeometry surfaceGeometry = BRepBuilderSurfaceGeometry.Create(surface, null);
        BRepBuilderSurfaceGeometry nurbsGeometry = BRepBuilderSurfaceGeometry.CreateNURBSSurface(
            degreeU, degreeV, knotsU, knotsV, controlPoints, weights, reverse, null);
        BRepBuilderSurfaceGeometry polyGeometry = BRepBuilderSurfaceGeometry.CreateNURBSSurface(
            degreeU, degreeV, knotsU, knotsV, controlPoints, reverse, null);
        BRepBuilderEdgeGeometry edgeGeometry = BRepBuilderEdgeGeometry.Create(curve);
        BRepBuilderEdgeGeometry lineGeometry = BRepBuilderEdgeGeometry.Create(point, XYZ.Zero);
        BRepBuilderGeometryId faceId = builder.AddFace(surfaceGeometry, false);
        BRepBuilderGeometryId loopId = builder.AddLoop(faceId);
        BRepBuilderGeometryId edgeId = builder.AddEdge(edgeGeometry);
        BRepBuilderGeometryId coEdgeId = builder.AddCoEdge(loopId, edgeId, false);
        builder.FinishLoop(loopId);
        builder.FinishFace(faceId);
        BRepBuilderOutcome outcome = builder.Finish();
        bool available = builder.IsResultAvailable();
        bool removed = builder.RemovedSomeFaces();
        GeometryObject result = builder.GetResult();
        Sink(permitted, nurbsGeometry, polyGeometry, lineGeometry, coEdgeId, outcome, available,
            removed, result);

        // (e) Layer 3: the SAT exporter. Returns bool per the XML docs.
        var satOptions = new SATExportOptions();
        bool exported = doc.Export("C:\\folder", "name",
            new System.Collections.Generic.List<ElementId> { viewId }, satOptions);
        Sink(exported);
    }

    /// <summary>
    /// The calls sRvt.Geometry adds (docs\GEOMETRY-PLAN.md, step G2), and its public methods that the
    /// round trip does not reach because they need a transaction.
    /// </summary>
    public static void GeometryLibrary(Document doc, Element element, GeometryInstance instance, Solid solid, Mesh mesh, PolyLine polyline, Curve curve)
    {
        // (a) Reading.
        GeometryElement symbol = instance.GetSymbolGeometry();
        Transform placement = instance.Transform;
        GeometryElement moved = symbol.GetTransformed(placement);
        BoundingBoxXYZ box = symbol.GetBoundingBox();
        Sink(moved, box.Transform, mesh.MaterialElementId, mesh.Vertices, mesh.get_Triangle(0).get_Index(0), placement.IsConformal);

        // (b) Building what is not an exact solid.
        using var tessellated = new TessellatedShapeBuilder();
        tessellated.Target = TessellatedShapeBuilderTarget.AnyGeometry;
        tessellated.Fallback = TessellatedShapeBuilderFallback.Mesh;
        tessellated.OpenConnectedFaceSet(true);
        var triangle = new TessellatedFace(new System.Collections.Generic.List<XYZ>(), ElementId.InvalidElementId);
        bool enough = tessellated.DoesFaceHaveEnoughLoopsAndVertices(triangle);
        tessellated.CloseConnectedFaceSet();
        tessellated.Build();
        var built = tessellated.GetBuildResult().GetGeometricalObjects();
        var builder = new BRepBuilder(BRepType.OpenShell);
        builder.SetAllowShortEdges();
        Sink(enough, built);

        // (c) Placing.
        Sink(SolidUtils.CreateTransformed(solid, placement), mesh.get_Transformed(placement),
            curve.CreateTransformed(placement), polyline.GetTransformed(placement));

        // (d) The library itself.
        var reader = new sRvt.Geometry.GeometryReader(new sRvt.Geometry.GeometryReadOptions { DetailLevel = ViewDetailLevel.Medium, TestRebuild = true, ExceptionMessages = true });
        var problems = new System.Collections.Generic.List<string>();
        GeometryBlob flattened = reader.Read(symbol, problems);
        BRepDef brep = reader.Read(solid, problems);
        TransformDef recorded = sRvt.Geometry.GeometryReader.ToDef(placement);
        Transform restored = sRvt.Geometry.GeometryReader.ToTransform(recorded);
        sRvt.Geometry.ElementGeometry read = reader.Read(element);
        PlacedShape shape = read.Node!.Shapes[0];
        var materials = sRvt.Geometry.GeometryImporter.FaceMaterialIds(doc, shape);
        var rebuilder = new sRvt.Geometry.GeometryRebuilder();
        Sink(rebuilder.Rebuild(brep, materials), rebuilder.Rebuild(flattened, recorded, materials), rebuilder.Bindings, restored);

        var direct = sRvt.Geometry.GeometryImporter.CreateDirectShape(
            doc, flattened, shape.Placement, new ElementId(BuiltInCategory.OST_GenericModel), "name", materials);
        var freeForm = sRvt.Geometry.GeometryImporter.CreateFreeForm(doc, flattened, shape.Placement, materials);
        Sink(direct, freeForm);
    }

    /// <summary>Consumes probe results so nothing reads as an unused local. Never called.</summary>
    private static void Sink(params object[] values)
    {
    }
}
