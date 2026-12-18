namespace sRvt.Compare {
    /// <summary>
    /// Which aspects of a capture <see cref="FamilyDiffEngine.Compare(FamilyReference, FamilyReference, DiffMode)"/>
    /// treats as significant.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two modes exist because a capture carries two kinds of identity, and only one of them is
    /// portable. An element's <c>UniqueId</c> and <c>ElementId</c> are <b>document-scoped</b>: stable
    /// across saves of one document, and completely fresh in a document rebuilt from the record.
    /// Its category, name, parameter values and relations are <b>structural</b>: they survive the
    /// rebuild, because they are what the rebuild reproduces.
    /// </para>
    /// <para>
    /// Comparing the wrong one gives the wrong answer in both directions. Compare a rebuilt family
    /// against its source capture literally and every element reads as removed-and-added, drowning
    /// the two changes that are real. Compare two captures of one document structurally and a
    /// delete-and-recreate that kept the same name reads as no change at all. Neither mode is a
    /// better version of the other; they answer different questions, so the caller picks.
    /// </para>
    /// </remarks>
    public enum DiffMode {
        /// <summary>
        /// Compare every recorded aspect, identity included. Elements pair by <c>UniqueId</c> first,
        /// id-valued parameters compare as raw numbers, and a drifted <c>ElementId</c> or
        /// <c>UniqueId</c> on a matched pair is reported as a change in its own right.
        /// <para>The default, and the historical behaviour of the two-argument overload.</para>
        /// </summary>
        Literal = 0,

        /// <summary>
        /// Compare the normalized structure, ignoring identity drift. Elements pair by category and
        /// name rather than <c>UniqueId</c>; an id-valued parameter is resolved to the identity of
        /// whichever captured element it points at before being compared, so renumbering is
        /// invisible while a genuine retarget still surfaces.
        /// </summary>
        Structure = 1
    }
}
