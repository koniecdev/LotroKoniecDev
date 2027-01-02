namespace LotroKoniecDev.AuthSystem.API;

/// <summary>
/// Event ID ranges: TranslationSystem 1000-1999, AuthSystem 2000-2999, Shared 3000-3999.
/// A retired number is never reused, so old log lines keep their meaning.
/// </summary>
internal static class EventIds
{
    // Exception Handlers (2100-2199)
    public const int ArgumentException = 2100;
    public const int BadHttpRequest = 2110;
    public const int ConcurrencyConflict = 2120;
    public const int ValidationFailure = 2140;
    public const int UnhandledException = 2150;

    // Change Password (2200-2209). 2200 is retired (#874).
    public const int ChangePasswordFailed = 2201;

    // Email Confirmation (2210-2219)
    public const int EmailConfirmationFailed = 2210;

    // GDPR Erasure (2220-2239). 2221 is retired: 2730 and 2732 split it (#962).
    public const int GdprErasureInitiated = 2220;
    public const int GdprDeletionFinalizerUserReadFailed = 2222;
    public const int GdprErasureAnonymizationFailed = 2223;
    public const int GdprErasureAuthAnonymized = 2224;
    public const int GdprErasureAuthFailed = 2225;
    public const int GdprErasureAccountDeleted = 2226;
    public const int GdprErasureArtifactsCleaned = 2227;
    public const int GdprErasureArtifactsCleanupFailed = 2228;
    public const int GdprErasureEmergencyLockout = 2229;
    public const int GdprErasureEmergencyLockoutFailed = 2230;
    // 2235-2237 are retired: the deletion e-mails go through the outbox (ADR-0038).
    public const int GdprDeletionScheduled = 2231;
    public const int GdprDeletionCancelled = 2232;
    public const int GdprDeletionFinalized = 2233;
    public const int GdprCancelTokenInvalid = 2234;
    public const int GdprDeletionFinalizerRunFailed = 2238;
    public const int GdprDeletionFinalizerUserFailed = 2239;

    // Data Export (2240-2249). 2241 is retired: the GET logs a read (2244) and the password-gated POST
    // owns the export lines (#690).
    public const int ExportDataDownloaded = 2242;
    public const int ExportDataRefused = 2243;
    public const int AccountDataRead = 2244;
    public const int ExportDataRefusedForUnknownAccount = 2245;

    // Forgot Password (2250-2259). 2251 is retired (ADR-0038).
    public const int ForgotPasswordNonExistent = 2250;

    // Logout (2260-2269)
    public const int UserLoggedOut = 2260;
    public const int SignOutFoundNoSession = 2261;

    // Registration (2270-2279). 2273 is the sign-up form; 2271, 2272 and 2274 are the page behind the mailed
    // link. Nothing logs 2270. 2275 is retired: the dispatch logs 2775 instead (ADR-0093).
    public const int RegisterEmailFallback = 2270;
    public const int RegisterConcurrentRace = 2271;
    public const int RegisterReservedAddressRefused = 2272;
    public const int RegisterMailboxThrottled = 2273;
    public const int RegisterCompleted = 2274;

    // Resend Confirmation (2280-2289)
    public const int ResendConfirmNonExistent = 2280;
    public const int ResendConfirmAlreadyConfirmed = 2281;
    public const int ResendConfirmEmailFailed = 2282;
    public const int ResendConfirmThrottled = 2283;

    // Reset Password (2290-2299). 2291 is retired (#874).
    public const int ResetPasswordFailed = 2290;

    // Token Revocation (2300-2309). 2300 is retired (#349).
    public const int UserSessionsRevoked = 2301;
    public const int UserSessionsRevocationFailed = 2302;
    public const int SingleSessionRevoked = 2303;
    public const int SingleSessionRevocationFailed = 2304;

    // Token Pruning and Sign-in Sessions (2310-2319)
    public const int OpenIddictPruneCompleted = 2310;
    public const int OpenIddictPruneFailed = 2311;
    public const int SignInSessionPruneCompleted = 2312;
    public const int SignInSessionPruneFailed = 2313;
    public const int SignInSessionUnreadable = 2314;
    public const int SignInSessionNotEndedAtSignOut = 2315;
    public const int SignInSessionNotRenewed = 2316;

    // Outbox Relay (2320-2329)
    public const int OutboxRelayPassFailed = 2320;
    public const int OutboxMessagePublishFailed = 2321;
    public const int OutboxMessageUnroutable = 2322;

    // Email Dispatch Consumer (2330-2339)
    public const int EmailConsumerConnectFailed = 2330;
    public const int EmailConsumerStarted = 2331;
    public const int EmailConsumerPoisonMessage = 2332;
    public const int EmailConsumerTransientFailure = 2333;
    public const int EmailConsumerUnexpectedError = 2334;
    public const int EmailConfirmationUserGone = 2335;
    public const int EmailConfirmationAlreadyConfirmed = 2336;
    public const int EmailConfirmationAddressMissing = 2337;
    public const int EmailConsumerTeardownWarning = 2338;
    public const int EmailConsumerRetriesExhausted = 2339;

    // Inbox deduplication (2340-2349)
    public const int EmailConsumerDuplicateSkipped = 2340;
    public const int EmailConsumerInboxRaceLost = 2341;
    public const int EmailConsumerMessageIdUnusable = 2342;
    public const int EmailConsumerUnknownMessageType = 2343;

    // Startup (2350-2359)
    public const int StartupTransientDatabaseFailure = 2350;
    public const int AdminSeededWithoutPassword = 2351;
    public const int AdminSeedPasswordIgnored = 2352;
    public const int AdminSeedUsernameTaken = 2353;
    public const int AdminSeedEmailTakenWithoutAdminRole = 2354;
    public const int AdminSeedEmailReservedForUndo = 2355;

    // Password Reset Dispatch (2360-2369)
    public const int PasswordResetUserGone = 2360;
    public const int PasswordResetAddressMissing = 2361;
    public const int PasswordResetDeletionScheduled = 2362;

    // Deletion-Scheduled Dispatch (2370-2379)
    public const int DeletionScheduledUserGone = 2370;
    public const int DeletionScheduledScheduleGone = 2371;
    public const int DeletionScheduledWindowOver = 2372;
    public const int DeletionScheduledAddressMissing = 2373;
    public const int DeletionScheduledPreviousAddressNotified = 2374;
    public const int DeletionScheduledPreviousAddressFailed = 2375;

    // Deletion-Cancelled Dispatch (2380-2389)
    public const int DeletionCancelledUserGone = 2380;
    public const int DeletionCancelledRescheduled = 2381;
    public const int DeletionCancelledAddressMissing = 2382;

    // Refused code exchange or refresh (2390-2399). Both grants share each number for the same case (#977).
    public const int TokenGrantRefusedNoSubject = 2390;
    public const int TokenGrantRefusedUserGone = 2391;
    public const int TokenGrantRefusedDeletionScheduled = 2392;
    public const int TokenGrantRefusedLockedOut = 2393;
    public const int TokenGrantRefusedStaleSecurityStamp = 2394;
    public const int TokenGrantRefusedTokenExpired = 2395;
    public const int TokenGrantRefusedByOpenIddict = 2396;
    public const int TokenGrantRefusalUserLookupFailed = 2397;
    public const int TokenGrantRefusedRolesChanged = 2398;

    // Change E-mail request / confirm / revert (2500-2519). 2502 and 2507 are retired: the dispatch logs
    // 2525 and 2526 instead (#860).
    public const int EmailChangeRequested = 2500;
    public const int EmailChangeSameAddress = 2501;
    public const int EmailChangeTokenInvalid = 2503;
    public const int EmailChangeApplied = 2504;
    public const int EmailChangeUpdateFailed = 2505;
    public const int EmailChangeConfirmRace = 2506;
    public const int EmailChangeConfirmAddressReserved = 2508;
    public const int EmailChangeRecipientThrottled = 2509;
    public const int EmailChangeRevertTokenInvalid = 2510;
    public const int EmailChangeReverted = 2511;
    public const int EmailChangeRevertFailed = 2512;
    public const int EmailChangeRevertAddressTaken = 2513;
    public const int EmailChangeRevertAlreadySettled = 2514;
    public const int EmailChangeRevertRace = 2515;
    public const int EmailChangeAlreadyApplied = 2516;
    public const int EmailChangeRevertAlreadyApplied = 2517;
    public const int EmailChangeRevertAddressReserved = 2518;

    // Change E-mail dispatch (2520-2529)
    public const int EmailChangeDispatchUserGone = 2520;
    public const int EmailChangeDispatchStaleRequest = 2521;
    public const int EmailChangeDispatchAddressMissing = 2522;
    public const int EmailChangeDispatchWarningFailed = 2523;
    public const int EmailChangeDispatchAccountErased = 2524;
    public const int EmailChangeDispatchAddressTaken = 2525;
    public const int EmailChangeDispatchAddressReserved = 2526;
    public const int EmailChangeDispatchAccountChanged = 2527;

    // Middleware (2400-2499)
    public const int UnauthorizedAccessAttempt = 2400;
    public const int ForbiddenAccessAttempt = 2401;

    // Pages (2600-2699). 2610 changed meaning with ADR-0038: it now marks the outbox write. 2640 is
    // retired: the registration handler logs 2274 instead (#860).
    public const int EmailConfirmedViaUi = 2600;
    public const int PasswordResetRequestQueued = 2610;
    public const int LoginUserNotFound = 2620;
    public const int LoginAccountLockedOut = 2621;
    public const int LoginWrongPassword = 2622;
    public const int LoginSuccessful = 2623;
    public const int LoginEmailNotConfirmed = 2624;
    public const int LoginDeletionScheduled = 2625;
    public const int LoginDeletionScheduledThrottled = 2626;
    public const int PasswordResetCompletedViaUi = 2630;
    public const int DeletionCancelledViaUi = 2650;
    public const int EmailChangeConfirmedViaUi = 2660;
    public const int EmailChangeRevertedViaUi = 2661;

    // GDPR Deletion Scheduling internals (2700-2709). 2701-2705 are retired (ADR-0038; 2704: the
    // shared revoker logs 2302, #872).
    public const int GdprDeletionSchedulingUpdateFailed = 2700;
    public const int GdprDeletionScheduleThrottled = 2706;

    // Forgot/Reset Password checks during the deletion window (2710-2719). 2710 is retired: the dispatch
    // processor logs 2362 instead (ADR-0038).
    public const int ResetPasswordDeletionScheduled = 2711;
    public const int PasswordResetRequestThrottled = 2712;

    // Password confirmation on the account endpoints (2720-2729). The export logs its refusal under 2243,
    // so every export attempt stays on one audit line (#690).
    public const int PasswordConfirmationThrottled = 2720;

    // GDPR Erasure, continued (2730-2739). The 2220-2239 range is full.
    public const int GdprErasureSaveLandedAfterAll = 2730;
    public const int GdprErasureSaveOutcomeUnknown = 2731;
    public const int GdprErasureNoLongerWaiting = 2732;
    public const int GdprErasureUnneededLockoutFailed = 2733;
    public const int GdprErasureSaveCheckFailedAfterFailedLock = 2734;
    public const int GdprErasureLockoutFailedOnLockedAccount = 2735;
    public const int GdprErasedAccountMessagesScrubbed = 2736;
    public const int GdprErasedAccountMessagesScrubFailed = 2737;
    public const int GdprErasuresAnnounced = 2738;
    public const int GdprErasuresAnnounceFailed = 2739;

    // Breached-password check (2740-2749). Its "could not check" warnings are 3300-3303 in the
    // Infrastructure assembly (ADR-0066).
    public const int PasswordRefusedAsBreached = 2740;

    // Email Dispatch Consumer, continued (2750-2759). The 2330-2339 range is full.
    public const int EmailConsumerDetached = 2750;
    public const int EmailConsumerQueueCheckFailed = 2751;

    // Cancel-deletion link (2760-2769). The 2220-2239 range is full.
    public const int GdprCancelWindowOver = 2760;

    // Registration dispatch (2770-2779). 2770-2773 are the notice that releases before #1151 queued (#860).
    public const int RegistrationAttemptedNoticeUserGone = 2770;
    public const int RegistrationAttemptedNoticeAccountErased = 2771;
    public const int RegistrationAttemptedNoticeAddressMissing = 2772;
    public const int RegistrationAttemptedNoticeAddressMovedOn = 2773;
    public const int RegistrationLinkSent = 2774;
    public const int RegistrationAddressTaken = 2775;
    public const int RegistrationAddressReserved = 2776;
    public const int RegistrationAddressErased = 2777;

    // Reviewer role given or taken away by the admin (2790-2799, #1488). 2780-2789 is reserved for the
    // security event trail (#695).
    public const int ReviewerRoleGranted = 2790;
    public const int ReviewerRoleRemoved = 2791;
    public const int ReviewerRoleChangeFailed = 2792;
}
