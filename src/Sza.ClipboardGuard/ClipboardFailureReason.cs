namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Typed failure reasons for clipboard guard operations (CLIPBOARD-GUARD 0.12).
    /// </summary>
    public enum ClipboardFailureReason
    {
        None = 0,
        ClipboardBusy,
        UnreadableBackup,
        OwnerDidNotRender,
        Unconvertible,
        OverCap,
        SeveralObjects,
        NothingToSend,
        WriteFailed,
        TakenOver,
        Cancelled,
    }

    /// <summary>
    /// Handoff outcome aligned with FileDO's <c>LaunchOutcome.ClipboardFailed</c> convention.
    /// </summary>
    public enum ClipboardHandoffOutcome
    {
        Succeeded = 0,
        ClipboardFailed = 1,
    }

    /// <summary>Typed result of a clipboard operation without a payload value.</summary>
    public readonly struct ClipboardOperationResult
    {
        private ClipboardOperationResult(bool succeeded, ClipboardFailureReason failureReason, string detail)
        {
            Succeeded = succeeded;
            FailureReason = failureReason;
            Detail = detail ?? string.Empty;
        }

        public bool Succeeded { get; }
        public ClipboardFailureReason FailureReason { get; }
        public ClipboardHandoffOutcome Outcome => Succeeded ? ClipboardHandoffOutcome.Succeeded : ClipboardHandoffOutcome.ClipboardFailed;
        public bool ClipboardFailed => !Succeeded;
        public string Detail { get; }

        public static ClipboardOperationResult Ok(string detail = "")
            => new ClipboardOperationResult(true, ClipboardFailureReason.None, detail);

        public static ClipboardOperationResult Fail(ClipboardFailureReason reason, string detail = "")
            => new ClipboardOperationResult(false, reason == ClipboardFailureReason.None ? ClipboardFailureReason.WriteFailed : reason, detail);
    }

    /// <summary>Typed result of a clipboard operation returning a payload value.</summary>
    public readonly struct ClipboardOperationResult<T>
    {
        private ClipboardOperationResult(bool succeeded, T? value, ClipboardFailureReason failureReason, string detail)
        {
            Succeeded = succeeded;
            Value = value;
            FailureReason = failureReason;
            Detail = detail ?? string.Empty;
        }

        public bool Succeeded { get; }
        public T? Value { get; }
        public ClipboardFailureReason FailureReason { get; }
        public ClipboardHandoffOutcome Outcome => Succeeded ? ClipboardHandoffOutcome.Succeeded : ClipboardHandoffOutcome.ClipboardFailed;
        public bool ClipboardFailed => !Succeeded;
        public string Detail { get; }

        public static ClipboardOperationResult<T> Ok(T value, string detail = "")
            => new ClipboardOperationResult<T>(true, value, ClipboardFailureReason.None, detail);

        public static ClipboardOperationResult<T> Fail(ClipboardFailureReason reason, string detail = "")
            => new ClipboardOperationResult<T>(false, default, reason == ClipboardFailureReason.None ? ClipboardFailureReason.WriteFailed : reason, detail);
    }
}
