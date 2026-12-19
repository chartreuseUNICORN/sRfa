using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace sRvt.Compose.Revit;

/// <summary>A run: everything in it can be undone as one, and becomes one item in the Undo menu.</summary>
internal sealed class RunScope : IComposeScope
{
    private readonly TransactionGroup _group;

    public RunScope(Document document, string name)
    {
        _group = new TransactionGroup(document, name);
        if (_group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Revit did not start a transaction group.");
    }

    public void Commit()
    {
        try
        {
            var status = _group.Assimilate();
            if (status != TransactionStatus.Committed)
                throw new InvalidOperationException($"Revit did not keep the run: {status}.");
        }
        catch (Exception)
        {
            RollBack();
            throw;
        }
        finally
        {
            _group.Dispose();
        }
    }

    public void RollBack() => Undo.Finish("run", _group.GetStatus, _group.RollBack);
}

/// <summary>The work on one object: a transaction of its own, so that what Revit reports at its end belongs to the object.</summary>
internal sealed class ObjectScope : IObjectScope
{
    private readonly Transaction _transaction;
    private readonly FailureRecorder _failures = new();

    public ObjectScope(Document document, string name)
    {
        _transaction = new Transaction(document, name);
        if (_transaction.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Revit did not start a transaction.");

        _transaction.SetFailureHandlingOptions(_transaction.GetFailureHandlingOptions()
            .SetFailuresPreprocessor(_failures)
            .SetClearAfterRollback(true));
    }

    public IReadOnlyList<string> Warnings => _failures.Warnings;

    public void Commit()
    {
        TransactionStatus status;
        try
        {
            status = _transaction.Commit();
        }
        catch (Exception)
        {
            RollBack();
            throw;
        }

        if (status == TransactionStatus.Committed) return;

        // It can also be Pending, and then nothing has been undone.
        RollBack();
        throw new InvalidOperationException(_failures.Errors.Count > 0
            ? $"Revit undid it: {string.Join(" ", _failures.Errors)}"
            : $"Revit did not keep it: {status}.");
    }

    public void RollBack() => Undo.Finish("object", _transaction.GetStatus, _transaction.RollBack);
}

internal static class Undo
{
    /// <summary>
    /// Undoes what is still open, and makes sure of it: RevitAPI.xml says that undoing can be delayed
    /// by failure handling, and to always check the status that comes back.
    /// </summary>
    public static void Finish(string what, Func<TransactionStatus> getStatus, Func<TransactionStatus> rollBack)
    {
        TransactionStatus status;
        try
        {
            status = getStatus();
            if (status == TransactionStatus.Started)
                status = rollBack();
        }
        catch (Exception exception)
        {
            throw new ComposeUndoException($"Revit could not undo the {what}: {exception.Message}", exception);
        }

        if (status != TransactionStatus.RolledBack)
            throw new ComposeUndoException($"Revit did not undo the {what}: {status}.");
    }
}

/// <summary>
/// Answers everything Revit has to report at the end of a transaction, so that it opens no dialog: a
/// warning is noted and dismissed, and anything worse undoes the transaction.
/// </summary>
/// <remarks>An error is never resolved, because Revit's usual resolution is to delete elements.</remarks>
internal sealed class FailureRecorder : IFailuresPreprocessor
{
    private readonly List<string> _warnings = new();
    private readonly List<string> _errors = new();

    public IReadOnlyList<string> Warnings => _warnings;

    public IReadOnlyList<string> Errors => _errors;

    public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
    {
        var failed = false;
        foreach (var message in failuresAccessor.GetFailureMessages())
        {
            var text = message.GetDescriptionText();
            if (message.GetSeverity() == FailureSeverity.Warning)
            {
                Note(_warnings, text);
                failuresAccessor.DeleteWarning(message);
            }
            else
            {
                Note(_errors, text);
                failed = true;
            }

            GC.KeepAlive(message);
        }

        if (!failed) return FailureProcessingResult.Continue;

        // Without this Revit shows the errors although the transaction is undone.
        failuresAccessor.SetFailureHandlingOptions(failuresAccessor.GetFailureHandlingOptions().SetClearAfterRollback(true));
        return FailureProcessingResult.ProceedWithRollBack;
    }

    /// <summary>Revit may ask more than once in one transaction.</summary>
    private static void Note(List<string> texts, string text)
    {
        if (!texts.Contains(text))
            texts.Add(text);
    }
}
