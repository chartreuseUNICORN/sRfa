namespace sRfa.Compare {
    /// <summary>
    /// Which aspects of a capture <see cref="FamilyDiffEngine.Compare(FamilyReference, FamilyReference, DiffMode)"/>
    /// treats as significant.
    /// </summary>
    public enum DiffMode {
        /// <summary>
        /// Compare every recorded aspect, identity included. Elements pair by <c>UniqueId</c> first,
        /// id-valued parameters compare as raw numbers, and a drifted <c>ElementId</c> or
        /// <c>UniqueId</c> on a matched pair is reported as a change in its own right. The default.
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
