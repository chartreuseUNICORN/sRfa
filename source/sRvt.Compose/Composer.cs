using System;
using System.Collections.Generic;

namespace sRvt.Compose;

/// <summary>Composes chosen objects of a capture into a target document.</summary>
public static class Composer
{
    /// <summary>
    /// Compose every chosen object that can be, and report on each. An object that fails does not
    /// stop the others, unless <see cref="ComposeRequest.AllOrNothing"/> is set.
    /// </summary>
    public static ComposeResult Compose(ComposeRequest request, IComposeExecutor executor) =>
        Compose(request, executor, ComposeSupport.Rows);

    /// <summary>Compose the one object <paramref name="request"/> names, with what it depends on if the request asks for that.</summary>
    /// <exception cref="ComposeNotSupportedException">It is of a kind that cannot be composed. Nothing was changed.</exception>
    /// <exception cref="ArgumentException">The request names more than one object.</exception>
    public static ComposeResult ComposeOne(ComposeRequest request, IComposeExecutor executor)
    {
        if (request is { Keys.Count: not 1 }) throw new ArgumentException("Name exactly one object.", nameof(request));

        var plan = Plan(request!, executor, ComposeSupport.Rows);
        var item = plan.Items[request!.Keys[0]];
        if (item.Unsupported)
            throw new ComposeNotSupportedException(item.Node!.Class, item.Key, item.Support!.Reason!);

        return new ComposeRun(plan, executor, request.AllOrNothing).Execute();
    }

    internal static ComposeResult Compose(ComposeRequest request, IComposeExecutor executor, IReadOnlyList<SupportRow> rows) =>
        new ComposeRun(Plan(request, executor, rows), executor, request.AllOrNothing).Execute();

    private static ComposePlan Plan(ComposeRequest request, IComposeExecutor executor, IReadOnlyList<SupportRow> rows)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (executor is null) throw new ArgumentNullException(nameof(executor));

        return new ComposePlan(request, executor, rows);
    }
}
