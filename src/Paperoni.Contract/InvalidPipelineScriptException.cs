namespace Paperoni.Contract;

public class InvalidPipelineScriptException : Exception
{
    public InvalidPipelineScriptException(string message) : base(message)
    {
    }

    public InvalidPipelineScriptException(string message, Exception inner) : base(message, inner)
    {
    }
}
