namespace ApexRig.Core.NvidiaDriver;

/// <param name="Removed">Cache files deleted.</param>
/// <param name="Skipped">Files or folders left in place (in use, access denied, or a link that wasn't followed).</param>
/// <param name="UserCachesSkipped">No signed-in user could be resolved, so no per-user cache was touched (the elevated
/// account's own folders are never cleared by mistake); the machine-wide cache was still cleared.</param>
public sealed record CacheClearResult(int Removed, IReadOnlyList<string> Skipped, bool UserCachesSkipped);

/// <summary>
/// NVIDIA's shader caches: <c>DXCache</c>, <c>GLCache</c> and <c>OptixCache</c> under the user's
/// <c>%LOCALAPPDATA%\NVIDIA\</c>, and <c>%ProgramData%\NVIDIA Corporation\NV_Cache</c>. Games rebuild them on first launch.
/// </summary>
public interface IShaderCaches
{
    /// <param name="allUsers">Every user profile on the PC (deep clean) instead of only the signed-in user's.</param>
    /// <remarks>Missing folders are fine; never follows links; never throws for a file it can't delete.</remarks>
    CacheClearResult Clear(bool allUsers);
}
