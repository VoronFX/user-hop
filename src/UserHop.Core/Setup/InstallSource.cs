namespace UserHop;

// What install copies: the program, and the windowed copy for Windows before 11 24H2, which the release
// build carries inside the program.
internal sealed record InstallSource(string ProgramPath, Func<Stream>? OpenWindowedCopy);
