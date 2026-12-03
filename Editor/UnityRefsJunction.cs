/*---------------------------------------------------------------------------------------------
 *  Copyright (c) Unity Technologies.
 *  Copyright (c) Microsoft Corporation. All rights reserved.
 *  Licensed under the MIT License. See License.txt in the project root for license information.
 *--------------------------------------------------------------------------------------------*/
#if !UNITY_MSBUILD_ENABLED
using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace Microsoft.Unity.VisualStudio.Editor
{
	/// <summary>
	/// C# Dev Kit stores resolved reference paths in its project-data cache (.lscache)
	/// as paths relative to the project. Absolute references that live on a different
	/// drive than the project (e.g. Unity install on C:, project on M:) are rewritten
	/// into an unloadable "../../../C:/..." form, so the language server silently drops
	/// framework assemblies (mscorlib, netstandard, System.*, facades) and reports
	/// CS0518/CS0012 while CLI builds stay green.
	/// To keep every reference inside the project cone, Unity-install references are
	/// routed through this junction (Temp/UnityRefs -> Unity version directory).
	/// Junctions require no admin rights, are re-created automatically when missing
	/// or retargeted (Unity upgrade), and Temp/ is excluded from assets, git and IDE.
	/// If the junction cannot be established, generation falls back to absolute paths
	/// (previous behavior) and logs a warning instead of failing.
	/// </summary>
	internal static class UnityRefsJunction
	{
		internal const string JunctionDirName = "UnityRefs";
		private const string TargetMarkerFileName = "UnityRefs.target";
		private const int LinkProcessTimeoutMs = 30000;

		internal static string GetJunctionPath(string projectDirectory)
		{
			return Path.Combine(projectDirectory, "Temp", JunctionDirName);
		}

		internal static bool TryGetUnityInstallRoot(out string installRoot)
		{
			installRoot = null;
			try
			{
				var appPath = UnityEditor.EditorApplication.applicationPath;
				if (string.IsNullOrEmpty(appPath))
					return false;

				// Windows Hub layout: <version>/Editor/Unity.exe -> <version>
				// macOS bundle layout: <version>/Unity.app/Contents/MacOS/Unity -> <version>/Unity.app
				var dir = Path.GetDirectoryName(appPath);
				for (var i = 0; i < 5 && !string.IsNullOrEmpty(dir); i++)
				{
					if (Directory.Exists(Path.Combine(dir, "Editor", "Data")))
					{
						installRoot = dir;
						return true;
					}

					if (dir.EndsWith("Unity.app", StringComparison.OrdinalIgnoreCase) &&
						Directory.Exists(Path.Combine(dir, "Contents", "Managed")))
					{
						installRoot = dir;
						return true;
					}

					dir = Path.GetDirectoryName(dir);
				}
			}
			catch (Exception exception)
			{
				UnityEngine.Debug.LogWarning($"[UnityRefs] Cannot locate Unity install root: {exception.Message}");
			}

			return false;
		}

		/// <summary>
		/// Maps an absolute Unity-install reference to a project-relative path through
		/// the junction (e.g. Temp/UnityRefs/Editor/Data/...). Returns false for any
		/// other path, leaving existing handling untouched.
		/// </summary>
		internal static bool TryMapToJunction(string fullReference, string projectDirectory, out string junctionRelativePath)
		{
			junctionRelativePath = null;
			try
			{
				if (string.IsNullOrEmpty(fullReference) || !Path.IsPathRooted(fullReference))
					return false;

				if (!TryGetUnityInstallRoot(out var installRoot))
					return false;

				var normalized = fullReference.NormalizePathSeparators();
				var root = installRoot.NormalizePathSeparators().TrimEnd(Path.DirectorySeparatorChar);

				if (!normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
					return false;

				var subPath = normalized.Substring(root.Length + 1);
				if (string.IsNullOrEmpty(subPath))
					return false;

				junctionRelativePath = Path.Combine("Temp", JunctionDirName, subPath);
				return true;
			}
			catch (Exception)
			{
				return false;
			}
		}

		internal static void EnsureUnityRefsJunction(string projectDirectory)
		{
			try
			{
				if (!TryGetUnityInstallRoot(out var installRoot))
					return;

				var junctionPath = GetJunctionPath(projectDirectory);
				var markerPath = Path.Combine(projectDirectory, "Temp", TargetMarkerFileName);

				string marker = null;
				try
				{
					if (File.Exists(markerPath))
						marker = File.ReadAllText(markerPath).Trim();
				}
				catch (IOException)
				{
					// unreadable marker: recreate below
				}

				if (string.Equals(marker, installRoot, StringComparison.OrdinalIgnoreCase) &&
					Directory.Exists(junctionPath))
					return;

				// Remove a stale link. Non-recursive delete unlinks a junction
				// without touching its target; it refuses real non-empty dirs.
				try
				{
					var info = new DirectoryInfo(junctionPath);
					if (info.Exists || File.Exists(junctionPath))
						info.Delete();
				}
				catch (Exception exception)
				{
					UnityEngine.Debug.LogWarning($"[UnityRefs] Cannot remove stale link '{junctionPath}': {exception.Message}. Falling back to absolute HintPaths.");
					return;
				}

				try
				{
					Directory.CreateDirectory(Path.GetDirectoryName(junctionPath));
				}
				catch (Exception exception)
				{
					UnityEngine.Debug.LogWarning($"[UnityRefs] Cannot create Temp directory: {exception.Message}. Falling back to absolute HintPaths.");
					return;
				}

				if (!CreateLink(junctionPath, installRoot) || !Directory.Exists(junctionPath))
				{
					UnityEngine.Debug.LogWarning($"[UnityRefs] Cannot link '{junctionPath}' -> '{installRoot}'. Falling back to absolute HintPaths.");
					return;
				}

				try
				{
					File.WriteAllText(markerPath, installRoot);
				}
				catch (IOException exception)
				{
					UnityEngine.Debug.LogWarning($"[UnityRefs] Cannot write marker '{markerPath}': {exception.Message}. The link will be re-created on the next sync.");
				}
			}
			catch (Exception exception)
			{
				UnityEngine.Debug.LogWarning($"[UnityRefs] Unexpected error while ensuring UnityRefs junction: {exception.Message}. Falling back to absolute HintPaths.");
			}
		}

		private static bool CreateLink(string linkPath, string targetPath)
		{
			try
			{
#if UNITY_EDITOR_WIN
				var comSpec = Environment.GetEnvironmentVariable("ComSpec");
				if (string.IsNullOrEmpty(comSpec))
					comSpec = "cmd.exe";

				// mklink is a cmd builtin; forward slashes are normalized for it.
				var startInfo = new ProcessStartInfo(comSpec,
					"/c mklink /J \"" + linkPath.Replace('/', '\\') + "\" \"" + targetPath.Replace('/', '\\') + "\"")
				{
					CreateNoWindow = true,
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};
#else
				var startInfo = new ProcessStartInfo("/bin/ln",
					"-sfn \"" + targetPath + "\" \"" + linkPath + "\"")
				{
					CreateNoWindow = true,
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};
#endif
				using (var process = Process.Start(startInfo))
				{
					if (process == null)
						return false;

					if (!process.WaitForExit(LinkProcessTimeoutMs))
					{
						try { process.Kill(); } catch (Exception) { /* already exiting */ }
						return false;
					}

					return process.ExitCode == 0;
				}
			}
			catch (Exception exception)
			{
				UnityEngine.Debug.LogWarning($"[UnityRefs] Link creation failed: {exception.Message}");
				return false;
			}
		}
	}
}
#endif
