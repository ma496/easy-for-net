namespace Backend.Features.Identity.Core;

/// <summary>
/// Why a sign-in was refused, as the audit log keeps it. A refusal after the right password has the code it
/// is answered with (<see cref="ErrorCodes"/>), such as <c>userNotActive</c>. These two are the ones the
/// answer does not tell apart.
/// </summary>
static class SignInFailureReasons
{
    /// <summary>Nobody has the username or email given.</summary>
    public const string UnknownAccount = "unknownAccount";

    /// <summary>The password was wrong.</summary>
    public const string WrongPassword = "wrongPassword";

    /// <summary>The reason of a refusal, from the error it is answered with.</summary>
    /// <param name="refusal">The refusal.</param>
    public static string? Of(ValidationFailureException refusal) => refusal.Failures?.LastOrDefault()?.ErrorCode;
}
