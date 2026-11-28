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
    Conflict
}
