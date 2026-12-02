namespace XrmRun
{
    /// <summary>
    /// What <c>ctx.TryAs</c> returns (spec 5): whether Dataverse refused the body's requests for want of access, and why. A body
    /// that ran to its end is not <see cref="Denied"/>.
    /// </summary>
    public sealed class TryResult
    {
        TryResult(bool denied, string privilege, string message)
        {
            Denied = denied;
            Privilege = privilege;
            Message = message;
        }

        /// <summary>The body ran to its end.</summary>
        public static readonly TryResult Allowed = new TryResult(false, null, null);

        /// <summary>Dataverse refused a request of the body for want of access.</summary>
        /// <param name="privilege">The privilege Dataverse named as missing, like <c>prvDeleteAccount</c>; null when it named none.</param>
        /// <param name="message">Dataverse's own message.</param>
        public static TryResult DeniedBy(string privilege, string message) => new TryResult(true, privilege, message);

        /// <summary>True when Dataverse refused a request of the body for want of access; the body stopped there.</summary>
        public bool Denied { get; }

        /// <summary>The privilege Dataverse named as missing, like <c>prvDeleteAccount</c>; null when allowed, or when it named none (a record the user may not touch).</summary>
        public string Privilege { get; }

        /// <summary>Dataverse's message for the refusal; null when allowed.</summary>
        public string Message { get; }

        public override string ToString() => !Denied ? "Allowed" : "Denied" + (Privilege == null ? "" : ": " + Privilege);
    }
}
