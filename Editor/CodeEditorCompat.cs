/*---------------------------------------------------------------------------------------------
 *  Copyright (c) Microsoft Corporation. All rights reserved.
 *  Licensed under the MIT License. See License.txt in the project root for license information.
 *--------------------------------------------------------------------------------------------*/

using System;
using System.Collections;
using System.Reflection;
using Unity.CodeEditor;

namespace Microsoft.Unity.VisualStudio.Editor
{
	/// <summary>
	/// Code editor registration lookup for editors older than the 2021.3 baseline upstream supports, where
	/// Unity.CodeEditor.CodeEditor keeps the registry to itself:
	/// <list type="bullet">
	/// <item>2019.4 (checked against 2019.4.41f2): <c>Editor</c> and <c>GetCodeEditorForPath(string)</c> are
	/// public, so the helper is invoked reflectively.</item>
	/// <item>2019.2 and 2020.x (checked against 2019.2.23f1 and 2020.3.49f1): <c>Editor</c> is internal and
	/// <c>GetCodeEditorForPath(string)</c> does not exist, so the same lookup is done by walking the private
	/// registry list with the public <see cref="IExternalCodeEditor"/> contract.</item>
	/// </list>
	/// </summary>
	internal static class CodeEditorCompat
	{
		// internal static CodeEditor Editor { get; } on 2019.2 and 2020.x, public on 2019.4 and 2022.1+
		private static readonly Lazy<CodeEditor> _lazyEditor = new Lazy<CodeEditor>(() =>
			typeof(CodeEditor)
				.GetProperty("Editor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
				?.GetValue(null) as CodeEditor);

		// absent on 2019.2 and 2020.x, so this is expected to be null there
		private static readonly Lazy<MethodInfo> _lazyGetCodeEditorForPath = new Lazy<MethodInfo>(() =>
			typeof(CodeEditor).GetMethod(
				"GetCodeEditorForPath",
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
				null,
				new[] { typeof(string) },
				null));

		private static readonly Lazy<FieldInfo> _lazyExternalCodeEditors = new Lazy<FieldInfo>(() =>
			typeof(CodeEditor).GetField("m_ExternalCodeEditors", BindingFlags.Instance | BindingFlags.NonPublic));

		/// <summary>
		/// Returns the registered code editor claiming <paramref name="path"/>, or null when there is none.
		/// </summary>
		public static IExternalCodeEditor GetCodeEditorForPath(string path)
		{
			var editor = _lazyEditor.Value;
			if (editor == null)
				return null;

			if (_lazyGetCodeEditorForPath.Value != null)
				return _lazyGetCodeEditorForPath.Value.Invoke(editor, new object[] { path }) as IExternalCodeEditor;

			// The lookup helper is private to UnityEditor here: walk the registry the same way it does,
			// where the first editor claiming the path wins.
			if (!(_lazyExternalCodeEditors.Value?.GetValue(editor) is IEnumerable registry))
				return null;

			foreach (var registration in registry)
				if (registration is IExternalCodeEditor candidate && candidate.TryGetInstallationForPath(path, out _))
					return candidate;

			return null;
		}
	}
}
