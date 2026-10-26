using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// The self test drives the real reader and geometry, so it is given access to the internal types
// instead of reaching them all through reflection.
[assembly: InternalsVisibleTo("AirportSurveillanceRadarSelfTest")]

[assembly: AssemblyTitle("Airport Surveillance Radar (ASR)")]
[assembly: AssemblyDescription("Shows an airport's runway layout, centred on the runway middle, with the centreline extensions.")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyProduct("Airport Surveillance Radar (ASR)")]
[assembly: AssemblyCopyright("")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]

[assembly: ComVisible(false)]
[assembly: Guid("5d2a7c31-8e64-4b0f-9a17-c3f6d2e845b9")]

[assembly: AssemblyVersion("1.8.0.0")]
[assembly: AssemblyFileVersion("1.8.0.0")]
