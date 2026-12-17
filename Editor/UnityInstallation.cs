/*---------------------------------------------------------------------------------------------
 *  Copyright (c) Microsoft Corporation. All rights reserved.
 *  Licensed under the MIT License. See License.txt in the project root for license information.
 *--------------------------------------------------------------------------------------------*/

using System;
using UnityEditor;
#if !UNITY_MSBUILD_ENABLED
using UnityEditor.Compilation;
#endif

namespace Microsoft.Unity.VisualStudio.Editor
{
	internal static class UnityInstallation
	{
		public static bool IsMainUnityEditorProcess
		{
			get
			{
				// Asset import workers did not exist before 2019.3, and the API only left
				// UnityEditor.Experimental to become AssetDatabase.IsAssetImportWorkerProcess in 2020.2.
#if UNITY_2020_2_OR_NEWER
				if (AssetDatabase.IsAssetImportWorkerProcess())
					return false;
#elif UNITY_2019_3_OR_NEWER
				if (UnityEditor.Experimental.AssetDatabaseExperimental.IsAssetImportWorkerProcess())
					return false;
#endif

				// ProcessLevel members were renamed over time: Secondary (2021.1+), Slave (2020.2+), and the
				// legacy Unity.MPE.ProcessLevel.UMP_SLAVE (public since 2020.1, internal in 2019.4 so unusable).
#if UNITY_2021_1_OR_NEWER
				if (UnityEditor.MPE.ProcessService.level == UnityEditor.MPE.ProcessLevel.Secondary)
					return false;
#elif UNITY_2020_2_OR_NEWER
				if (UnityEditor.MPE.ProcessService.level == UnityEditor.MPE.ProcessLevel.Slave)
					return false;
#elif UNITY_2020_1_OR_NEWER
				if (global::Unity.MPE.ProcessService.level == global::Unity.MPE.ProcessLevel.UMP_SLAVE)
					return false;
#endif

				return true;
			}
		}

		private static readonly Lazy<bool> _lazyIsInSafeMode = new Lazy<bool>(() =>
		{
			// internal static extern bool isInSafeMode { get {} }
			var ieu = typeof(EditorUtility);
			var pinfo = ieu.GetProperty("isInSafeMode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
			if (pinfo == null)
				return false;

			return Convert.ToBoolean(pinfo.GetValue(null));
		});

		public static bool IsInSafeMode => _lazyIsInSafeMode.Value;

#if !UNITY_MSBUILD_ENABLED
#if UNITY_2020_2_OR_NEWER
		// C# version that "latest" resolves to with the compiler Unity ships for .NET 10
		private static readonly Version _latestLanguageVersion = new Version(14, 0);
#endif

		public static Version LatestLanguageVersionSupported(Assembly assembly)
		{
#if UNITY_2020_2_OR_NEWER
			var languageVersion = assembly?.compilerOptions?.LanguageVersion;

			if (string.Equals(languageVersion, "latest", StringComparison.OrdinalIgnoreCase))
				return _latestLanguageVersion;

			if (Version.TryParse(languageVersion, out var result))
				return result;

			// if parsing fails, we know at least we have support for 8.0
			return new Version(8, 0);
#else
			return new Version(7, 3);
#endif
		}
#endif
	}
}
