namespace Ledger.Core;

/// <summary>The user entered something that can't be saved. The message is a sentence fit to show in a dialog.</summary>
public sealed class ValidationException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>An item can't be deleted because something still uses it. The message is a sentence fit to show in a dialog.</summary>
public sealed class InUseException(string message) : Exception(message);
