using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaCombatFx
    {
        private Texture3D _artifactDensityNoise;
        private Mesh _artifactShardMesh;

        private void WarmArtifactResources()
        {
            if (_artifactShader == null) _artifactShader = Resources.Load<Shader>("RealmOfAshes/ArtifactVfx");
            ArtifactShardMesh();
            if (!ArtifactLowQuality) ArtifactDensityNoise();
        }

        private Texture3D ArtifactDensityNoise()
        {
            if (_artifactDensityNoise != null) return _artifactDensityNoise;
            const int size = 32;
            var pixels = new Color32[size * size * size];
            for (int z = 0; z < size; z++)
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        Vector3 p = new Vector3(x, y, z) / size;
                        float n = PeriodicArtifactNoise(p * 4, 4) * .58f
                            + PeriodicArtifactNoise(p * 8, 8) * .29f
                            + PeriodicArtifactNoise(p * 16, 16) * .13f;
                        byte density = (byte)Mathf.RoundToInt(n * 255);
                        pixels[(z * size + y) * size + x] = new Color32(density, density, density, 255);
                    }
            _artifactDensityNoise = new Texture3D(size, size, size, TextureFormat.RGBA32, false)
            {
                name = "Artifact periodic density 32", wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave
            };
            _artifactDensityNoise.SetPixels32(pixels);
            _artifactDensityNoise.Apply(false, true);
            return _artifactDensityNoise;
        }

        private static float PeriodicArtifactNoise(Vector3 p, int period)
        {
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
            Vector3 f = p - new Vector3(x, y, z);
            f = new Vector3(f.x * f.x * (3 - 2 * f.x), f.y * f.y * (3 - 2 * f.y), f.z * f.z * (3 - 2 * f.z));
            float a = Mathf.Lerp(ArtifactLattice(x,y,z,period), ArtifactLattice(x+1,y,z,period), f.x);
            float b = Mathf.Lerp(ArtifactLattice(x,y+1,z,period), ArtifactLattice(x+1,y+1,z,period), f.x);
            float c = Mathf.Lerp(ArtifactLattice(x,y,z+1,period), ArtifactLattice(x+1,y,z+1,period), f.x);
            float d = Mathf.Lerp(ArtifactLattice(x,y+1,z+1,period), ArtifactLattice(x+1,y+1,z+1,period), f.x);
            return Mathf.Lerp(Mathf.Lerp(a,b,f.y), Mathf.Lerp(c,d,f.y), f.z);
        }

        private static float ArtifactLattice(int x, int y, int z, int period)
        {
            unchecked
            {
                uint h = (uint)((x % period + period) % period) * 374761393u
                    + (uint)((y % period + period) % period) * 668265263u
                    + (uint)((z % period + period) % period) * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                return (h & 65535) / 65535f;
            }
        }

        private Mesh ArtifactShardMesh()
        {
            if (_artifactShardMesh != null) return _artifactShardMesh;
            Vector3[] points = { new Vector3(0,.7f,0),new Vector3(-.4f,0,-.25f),
                new Vector3(.33f,-.06f,-.3f),new Vector3(.28f,.08f,.3f),new Vector3(-.26f,0,.3f),new Vector3(.05f,-.5f,.04f) };
            int[] triangles = {0,2,1, 0,3,2, 0,4,3, 0,1,4, 5,1,2, 5,2,3, 5,3,4, 5,4,1};
            var vertices = new Vector3[triangles.Length];
            var indices = new int[vertices.Length];
            var uv = new Vector2[vertices.Length];
            for(int i=0;i<vertices.Length;i++) { vertices[i]=points[triangles[i]]; indices[i]=i; uv[i]=new Vector2(vertices[i].x,vertices[i].y); }
            _artifactShardMesh = new Mesh { name="Artifact fractured stone", hideFlags=HideFlags.DontSave };
            _artifactShardMesh.vertices=vertices; _artifactShardMesh.triangles=indices; _artifactShardMesh.uv=uv;
            _artifactShardMesh.RecalculateNormals(); _artifactShardMesh.RecalculateBounds();
            return _artifactShardMesh;
        }

        private void DestroyArtifactResources()
        {
            ReleaseArtifactObject(_artifactDensityNoise); _artifactDensityNoise=null;
            ReleaseArtifactObject(_artifactShardMesh); _artifactShardMesh=null;
        }
    }
}
