namespace Application.Common;

public class UseCaseConflictException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

public sealed class ConcurrentWriteException(Exception innerException)
    : UseCaseConflictException("The reservation or event pool was changed by another request.", innerException);

public sealed class DuplicateWriteException(Exception innerException)
    : UseCaseConflictException("A unique value already exists.", innerException);

public sealed class EventPoolHasReservationsException(Exception? innerException = null)
    : UseCaseConflictException("The event pool cannot be deleted because it has linked reservations.", innerException);

public sealed class ResourceNotFoundException(string resource, Guid id)
    : InvalidOperationException($"{resource} '{id}' was not found.");
