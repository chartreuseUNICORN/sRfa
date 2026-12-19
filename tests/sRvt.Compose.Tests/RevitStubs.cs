// Stand-ins for the few Revit members that RevitScopes.cs uses. They do what RevitAPI.xml says of
// them, which is not proof that Revit does.
namespace Autodesk.Revit.DB;

internal enum TransactionStatus { Uninitialized, Started, RolledBack, Committed, Pending }

internal enum FailureProcessingResult { Continue, ProceedWithCommit, WaitForUserInput, ProceedWithRollBack }

internal enum FailureSeverity { None, Warning, Error, DocumentCorruption }

internal interface IFailuresPreprocessor
{
    FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor);
}

internal sealed class Document
{
    /// <summary>What the next commit has to report.</summary>
    public List<FailureMessageAccessor> Failures { get; } = [];

    public TransactionStatus AssimilateAs { get; set; } = TransactionStatus.Committed;
    public bool CommitThrows { get; set; }

    /// <summary>What undoing returns; null makes it throw.</summary>
    public TransactionStatus? RollBackAs { get; set; } = TransactionStatus.RolledBack;

    public TransactionStatus RollBack() => Ended = RollBackAs ?? throw new InvalidOperationException("in failure mode");

    public TransactionStatus Ended { get; set; }

    /// <summary>What Revit would have shown the user.</summary>
    public List<string> Shown { get; } = [];
}

internal sealed class FailureMessageAccessor(FailureSeverity severity, string text)
{
    public FailureSeverity GetSeverity() => severity;
    public string GetDescriptionText() => text;
}

internal sealed class FailureHandlingOptions
{
    public IFailuresPreprocessor? Preprocessor { get; private set; }
    public bool ClearAfterRollback { get; private set; }

    public FailureHandlingOptions SetFailuresPreprocessor(IFailuresPreprocessor preprocessor)
    {
        Preprocessor = preprocessor;
        return this;
    }

    public FailureHandlingOptions SetClearAfterRollback(bool clear)
    {
        ClearAfterRollback = clear;
        return this;
    }
}

internal sealed class FailuresAccessor(List<FailureMessageAccessor> failures, FailureHandlingOptions options)
{
    public IList<FailureMessageAccessor> GetFailureMessages() => failures.ToList();
    public void DeleteWarning(FailureMessageAccessor message) => failures.Remove(message);
    public FailureHandlingOptions GetFailureHandlingOptions() => options;
    public void SetFailureHandlingOptions(FailureHandlingOptions _) { }
}

internal sealed class Transaction(Document document, string name)
{
    private TransactionStatus _status;
    private FailureHandlingOptions _options = new();

    public string Name { get; } = name;
    public TransactionStatus Start() => _status = TransactionStatus.Started;
    public TransactionStatus GetStatus() => _status;
    public FailureHandlingOptions GetFailureHandlingOptions() => _options;
    public void SetFailureHandlingOptions(FailureHandlingOptions options) => _options = options;
    public TransactionStatus RollBack() => _status = document.RollBack();

    public TransactionStatus Commit()
    {
        if (document.CommitThrows) throw new InvalidOperationException("cannot commit");

        var answer = _options.Preprocessor?.PreprocessFailures(new FailuresAccessor(document.Failures, _options)) ?? FailureProcessingResult.Continue;
        var undone = answer == FailureProcessingResult.ProceedWithRollBack;
        if (!undone || !_options.ClearAfterRollback)
            document.Shown.AddRange(document.Failures.Select(f => f.GetDescriptionText()));
        return document.Ended = _status = undone ? TransactionStatus.RolledBack : TransactionStatus.Committed;
    }
}

internal sealed class TransactionGroup(Document document, string name) : IDisposable
{
    private TransactionStatus _status;

    public string Name { get; } = name;
    public TransactionStatus Start() => _status = TransactionStatus.Started;
    public TransactionStatus GetStatus() => _status;
    public TransactionStatus RollBack() => _status = document.RollBack();

    public TransactionStatus Assimilate()
    {
        if (document.AssimilateAs == TransactionStatus.Committed) _status = TransactionStatus.Committed;
        return document.Ended = document.AssimilateAs;
    }

    public void Dispose() { }
}
