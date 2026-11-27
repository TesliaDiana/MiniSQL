namespace MiniSQL.Core.Exceptions;

public class MiniSqlException : Exception
{
    public MiniSqlException(string message) : base(message) { }

    public MiniSqlException(string message, Exception innerException)
        : base(message, innerException) { }
}

public sealed class CorruptedPageException : MiniSqlException
{
    public CorruptedPageException(string message) : base(message) { }

    public CorruptedPageException(string message, Exception innerException)
        : base(message, innerException) { }
}

public sealed class ExecutionException : MiniSqlException
{
    public ExecutionException(string message) : base(message) { }
}

public sealed class StorageException : MiniSqlException
{
    public StorageException(string message) : base(message) { }

    public StorageException(string message, Exception innerException)
        : base(message, innerException) { }
}
