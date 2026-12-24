namespace LotroKoniecDev.SharedKernel.Enums;

public enum TypeOfError
{
    Validation,
    NotFound,
    DataConflict,
    Failure,
    Forbidden,
    TooManyRequests,

    /// <summary>
    /// The request was built on a state that changed since (409). <see cref="DataConflict"/> is a
    /// business rule that refuses the request whatever the state the caller saw (422).
    /// </summary>
    Conflict,

    /// <summary>
    /// The request names a version of the resource that is not the current one (412). Only the translation API
    /// maps this type and <see cref="PreconditionRequired"/> (#1589).
    /// </summary>
    PreconditionFailed,

    /// <summary>The request must name the version it was built on, and it named none (428).</summary>
    PreconditionRequired
}
