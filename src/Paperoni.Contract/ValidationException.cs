namespace Paperoni.Contract;

public class ValidationException : Exception
{
    public ValidationException(IReadOnlyList<string> failures)
        : base(string.Join(Environment.NewLine, failures))
    {
        Failures = failures;
    }

    public IReadOnlyList<string> Failures { get; }
}
