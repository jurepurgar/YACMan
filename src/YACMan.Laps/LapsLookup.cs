using YACMan.Abstractions.Credentials;

namespace YACMan.Laps;

// A null domain means the domain of the current machine; a null identity means use the current Windows account.
public sealed record LapsLookup(string? Domain, ExternalLookupIdentity? Identity);
