using System.Reflection;
using System.Runtime.InteropServices;

// NINA reads the plugin's identity and listing details from these attributes.
// The Guid must never change: NINA identifies the plugin by it.
[assembly: Guid("e41ee3a9-7f89-4316-97ea-b1e334d4b891")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
[assembly: AssemblyTitle("EkosLive")]
[assembly: AssemblyDescription("Control NINA from anywhere with ekoslive.com and the StellarMate App.")]
[assembly: AssemblyCompany("Jasem Mutlaq")]
[assembly: AssemblyProduct("EkosLive")]
[assembly: AssemblyCopyright("Copyright © 2026 Ikarus Technologies")]
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/ikarustechnologies/nina-plugin-ekoslive")]
[assembly: AssemblyMetadata("Homepage", "https://ekoslive.com")]
[assembly: AssemblyMetadata("Tags", "EkosLive,Remote,StellarMate,Web")]
[assembly: AssemblyMetadata("ChangelogURL", "https://github.com/ikarustechnologies/nina-plugin-ekoslive/blob/master/CHANGELOG.md")]
[assembly: AssemblyMetadata("FeaturedImageURL", "")]
[assembly: AssemblyMetadata("ScreenshotURL", "")]
[assembly: AssemblyMetadata("AltScreenshotURL", "")]
[assembly: AssemblyMetadata("LongDescription", @"Connects NINA to EkosLive, so you can watch and control your imaging PC from anywhere with ekoslive.com and the StellarMate App. No open ports or port forwarding are needed.

Sign in with your free EkosLive account in this plugin's options. Your PC then appears on ekoslive.com like any other observatory.

What works in this version:
* Mount: goto by RA and Dec, sync, park, unpark, tracking and abort, with the live position.
* Camera: previews and loops with exposure, gain, offset, binning, frame type and filter. Cooling on and off.
* Filter wheel: change filter.
* Every image NINA shows, including frames from your own sequences, appears on the website.

Not yet: goto by object name, focus, guiding, plate solving, and starting NINA sequences from the website.

EkosLive is made by Ikarus Technologies, the makers of StellarMate.")]
[assembly: ComVisible(false)]
