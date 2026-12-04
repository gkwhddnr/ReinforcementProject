using System;
using Unity.AI.Navigation;
using UnityEngine;

namespace Reinforce.LearningIntegration
{
    [DefaultExecutionOrder(-20000), DisallowMultipleComponent]
    public sealed class FlatCaptureArena : MonoBehaviour
    {
        [SerializeField] private Terrain terrain;
        [SerializeField] private TerrainCollider ground;
        [SerializeField] private NavMeshSurface surface;
        private TerrainData flatData;
        private UnityEngine.AI.NavMeshData flatNavigation;
        public bool IsReady { get; private set; }
        public string Failure { get; private set; }

        private void Awake()
        {
            try
            {
                if (!terrain || !ground || !surface || !terrain.terrainData)
                    throw new InvalidOperationException("Flat Capture requires its terrain, collider and navigation surface.");
                // Create private runtime data; never flatten or overwrite the shared map assets.
                var source = terrain.terrainData;
                flatData = new TerrainData { name = "Capture Flat Runtime", heightmapResolution = 33, size = source.size };
                flatData.SetHeights(0, 0, new float[33, 33]);
                if (source.terrainLayers.Length > 0)
                {
                    flatData.terrainLayers = new[] { source.terrainLayers[0] };
                    flatData.alphamapResolution = 16;
                    var alpha = new float[16, 16, 1];
                    for (int x = 0; x < 16; x++) for (int z = 0; z < 16; z++) alpha[x, z, 0] = 1f;
                    flatData.SetAlphamaps(0, 0, alpha);
                }
                terrain.terrainData = ground.terrainData = flatData;
                terrain.drawTreesAndFoliage = false;
                terrain.enabled = ground.enabled = true;
                surface.RemoveData();
                surface.navMeshData = null;
                Physics.SyncTransforms();
                surface.BuildNavMesh();
                flatNavigation = surface.navMeshData;
                if (!flatNavigation) throw new InvalidOperationException("Could not build the flat Capture navigation mesh.");
                IsReady = true;
            }
            catch (Exception error)
            {
                Failure = error.Message;
                Debug.LogException(error, this);
            }
        }

        private void OnDestroy()
        {
            if (flatNavigation)
            {
                if (surface) surface.RemoveData();
                Destroy(flatNavigation);
            }
            if (flatData) Destroy(flatData);
        }
    }
}
