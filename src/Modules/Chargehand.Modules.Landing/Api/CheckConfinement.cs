namespace Chargehand.Modules.Landing.Api;

/// <summary>How checks are confined. Each run gets a folder of its own under <see cref="StoreRoot"/> for what a later run may skip work on; the
/// records of the tree that lands move to <c>StoreRoot/trusted</c>, which no check can write.</summary>
/// <param name="Launcher">The argv that starts <see cref="CheckConfine.Run"/>; the runner adds <c>--rw PATH</c> pairs, <c>--</c> and the command.</param>
/// <param name="Writable">What every check may write besides its checkout, its own stage and its own temporary directory: build caches and the like.
/// None of them may hold, equal or sit inside the service's own folders or the stores; the service refuses to start otherwise.</param>
/// <remarks>Not covered: <c>chmod</c>, <c>utime</c> and extended attributes; unix sockets other than abstract ones, so a check can connect to the landing
/// socket; a branch that lands may still have written a pass under any key from its own checks; the home caches, the Go build cache and the NuGet folder
/// carry between checks; a derive step is granted the repository's object store and could rewrite a loose object, which git checks out without hashing it
/// again. Before this is switched on, each repository's suite is run once under the launcher.</remarks>
public sealed record CheckConfinement(string StoreRoot, IReadOnlyList<string> Launcher, IReadOnlyList<string> Writable);
