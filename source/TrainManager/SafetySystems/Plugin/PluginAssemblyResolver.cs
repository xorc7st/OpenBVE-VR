using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace TrainManager.SafetySystems
{
	/// <summary>Lets a .NET train plugin find the helper assemblies that ship next to it in the train folder.</summary>
	/// <remarks>
	/// Train plugins are loaded with Assembly.LoadFile, which does not probe the plugin's own folder for its
	/// dependencies. A plugin such as the R142's BVEC_ATS.dll references RouteSystemManager.dll,
	/// ConsistSystemManager.dll and NYCTSDB.dll in the same folder, and fails to load without this.
	/// </remarks>
	internal static class PluginAssemblyResolver
	{
		private static readonly object SyncRoot = new object();
		private static readonly List<string> ProbeFolders = new List<string>();
		private static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
		private static bool registered;

		/// <summary>Adds the folder of a plugin about to be loaded to the folders searched for missing assemblies.</summary>
		internal static void AddPluginFolder(string pluginFile)
		{
			string folder = Path.GetDirectoryName(pluginFile);
			if (string.IsNullOrEmpty(folder))
			{
				return;
			}
			lock (SyncRoot)
			{
				if (!ProbeFolders.Exists(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)))
				{
					ProbeFolders.Add(folder);
				}
				if (!registered)
				{
					AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
					registered = true;
				}
			}
		}

		private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
		{
			string name = new AssemblyName(args.Name).Name;
			if (string.IsNullOrEmpty(name) || name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			lock (SyncRoot)
			{
				if (Loaded.TryGetValue(name, out Assembly cached))
				{
					return cached;
				}
				// Prefer the folder of the assembly that asked, then every plugin folder seen so far.
				List<string> folders = new List<string>();
				if (args.RequestingAssembly != null && !string.IsNullOrEmpty(args.RequestingAssembly.Location))
				{
					folders.Add(Path.GetDirectoryName(args.RequestingAssembly.Location));
				}
				folders.AddRange(ProbeFolders);
				foreach (string folder in folders)
				{
					foreach (string extension in new[] { ".dll", ".exe" })
					{
						string candidate = Path.Combine(folder, name + extension);
						if (!File.Exists(candidate))
						{
							continue;
						}
						try
						{
							Assembly assembly = Assembly.LoadFile(candidate);
							Loaded[name] = assembly;
							return assembly;
						}
						catch
						{
							// not a loadable .NET assembly; keep looking
						}
					}
				}
			}
			return null;
		}
	}
}
