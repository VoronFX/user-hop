namespace UserHop;

// What install copies: the program, the windowed copy for Windows before 11 24H2, and the automatic sign-in
// DLL. The release build carries the last two inside the program.
internal sealed record InstallSource(string ProgramPath, Func<Stream>? OpenWindowedCopy, Func<Stream>? OpenSignInProvider);
