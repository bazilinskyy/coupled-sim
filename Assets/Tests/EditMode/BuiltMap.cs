using System;
using UnityEditor;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>
    /// Frees a map a test built. Destroying its game objects leaves the meshes, textures and materials the generator made
    /// in memory until a scene is loaded, which never happens between EditMode tests: over the 20 city maps they grew past
    /// the 16 GB of GitHub's runners, and the test run was killed (exit code 137).
    /// </summary>
    static class BuiltMap
    {
        /// <summary>Destroys the map and unloads what only it used; what static fields hold (shared textures) stays.</summary>
        public static void Free(ref GameObject root)
        {
            if (root == null) return;
            UnityEngine.Object.DestroyImmediate(root);
            root = null;
            GC.Collect();
            EditorUtility.UnloadUnusedAssetsImmediate(true);
        }
    }
}
