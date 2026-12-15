using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace InFlow.RouteStudy
{
    /// <summary>A still night grove with one tree that responds to the Phase 2 pulse clock.</summary>
    internal sealed class StudyForest : MonoBehaviour
    {
        private const float TreeHeight = 8.72f;
        private const float LightDepth = -.70f;
        private static readonly Color Gold = Tint(255, 190, 85);
        private static readonly int LevelProperty = Shader.PropertyToID("_Level");
        private static readonly int ShapeProperty = Shader.PropertyToID("_Shape");
        private static readonly int ProgressProperty = Shader.PropertyToID("_Progress");
        private static readonly int VeinCenterProperty = Shader.PropertyToID("_VeinCenter");
        private static readonly int VeinLevelProperty = Shader.PropertyToID("_VeinLevel");
        private static readonly int VeinColorProperty = Shader.PropertyToID("_VeinColor");
        private static readonly int EmissionProperty = Shader.PropertyToID("_EmissionColor");

        private readonly List<Mesh> meshes = new List<Mesh>();
        private readonly List<Material> materials = new List<Material>();
        private Transform forest;
        private Transform tree;
        private Transform movingLight;
        private Transform endpointGlow;
        private RectTransform practiceProgress, practiceFill;
        private Material leafMaterial, veinMaterial, lightMaterial, coreMaterial, rippleMaterial, sparkMaterial;
        private Shader surfaceShader, glowShader, spriteShader;
        private Texture2D haloTexture;
        private Vector3[] trunkPath;

        internal void Build(Transform parent)
        {
            if (forest != null) return;
            forest = Child(parent, "Still night grove", Vector3.zero);
            surfaceShader = Shader.Find("InFlow/Surface");
            if (surfaceShader == null) surfaceShader = Shader.Find("Unlit/Color");
            glowShader = Resources.Load<Shader>("StudyTreeGlow");
            if (glowShader == null) glowShader = surfaceShader;
            spriteShader = Shader.Find("Sprites/Default");
            haloTexture = MakeHalo();

            BuildGrove();
            tree = Child(forest, "Tree of Life", new Vector3(0f, 0f, 16.85f));
            tree.localScale = new Vector3(1f, .87f, 1f);
            BuildTree();
            BuildPracticeProgress();
            ResetFlow();
            forest.gameObject.SetActive(false);
        }

        internal void SetVisible(bool visible)
        {
            if (forest == null) return;
            if (!visible)
            {
                ResetFlow();
                HidePracticeProgress();
            }
            forest.gameObject.SetActive(visible);
        }

        // This is the whole practice clock, independent of individual cues and their direction.
        internal void SetPracticeProgress(float normalized)
        {
            if (practiceProgress == null) return;
            practiceFill.localScale = new Vector3(Mathf.Clamp01(normalized), 1f, 1f);
            if (!practiceProgress.gameObject.activeSelf) practiceProgress.gameObject.SetActive(true);
        }

        internal void HidePracticeProgress()
        {
            if (practiceProgress != null) practiceProgress.gameObject.SetActive(false);
        }

        private void BuildPracticeProgress()
        {
            // Anchor in the clearing, just below the roots from the seated viewpoint.
            var clock = new GameObject("Practice progress", typeof(RectTransform), typeof(Canvas));
            clock.SetActive(false);
            practiceProgress = (RectTransform)clock.transform;
            practiceProgress.SetParent(forest, false);
            practiceProgress.localPosition = new Vector3(0f, .36f, 5.3f);
            practiceProgress.localScale = Vector3.one * .0025f;
            practiceProgress.sizeDelta = new Vector2(640f, 8f);
            var canvas = clock.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = Camera.main;

            var track = clock.AddComponent<Image>();
            track.raycastTarget = false;
            track.color = new Color32(116, 127, 122, 155);
            var fill = new GameObject("Elapsed practice", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            fill.raycastTarget = false;
            fill.color = new Color32(231, 184, 104, 235);
            practiceFill = fill.rectTransform;
            practiceFill.SetParent(practiceProgress, false);
            practiceFill.anchorMin = practiceFill.anchorMax = practiceFill.pivot = new Vector2(0f, .5f);
            practiceFill.sizeDelta = practiceProgress.sizeDelta;
            practiceFill.anchoredPosition = Vector2.zero;

            var label = new GameObject("Practice label", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
            label.rectTransform.SetParent(practiceProgress, false);
            label.rectTransform.sizeDelta = new Vector2(640f, 100f);
            label.rectTransform.anchoredPosition = new Vector2(0f, -68f);
            label.font = Resources.Load<Font>("InFlow/CJK") ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = 54;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.color = new Color32(187, 191, 175, 228);
            label.text = "练习进度";
        }

        internal void ResetFlow() => UpdateFlow(0f, 0f);

        internal void UpdateFlow(float height01, float flowLevel, float finishProgress = -1f)
        {
            if (movingLight == null) return;
            float height = Mathf.Clamp01(height01);
            float level = Mathf.Clamp01(flowLevel);
            lightMaterial.SetFloat(LevelProperty, .38f * level);
            coreMaterial.SetFloat(LevelProperty, .46f * level);
            // Taper the vein accent toward both ends where the root and canopy have different amounts of geometry.
            float distanceFromEnd = Mathf.Min(height, 1f - height);
            float veinBlend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.065f, .25f, distanceFromEnd));
            veinMaterial.SetFloat(VeinLevelProperty, level * veinBlend);
            movingLight.gameObject.SetActive(level > 0f);
            bool finishing = level > 0f && finishProgress >= 0f && finishProgress < 1f;
            endpointGlow.gameObject.SetActive(finishing);
            if (level <= 0f) return;

            Vector3 point = AtHeight(height * TreeHeight);
            veinMaterial.SetVector(VeinCenterProperty, new Vector4(point.x, point.y, 0f, 0f));
            // The main light and the endpoint effects use the same depth and geometry in both directions.
            Vector3 lightCenter = new Vector3(point.x, point.y, LightDepth);
            movingLight.localPosition = lightCenter;
            if (!finishing) return;

            endpointGlow.localPosition = lightCenter;
            rippleMaterial.SetFloat(ProgressProperty, finishProgress);
            rippleMaterial.SetFloat(LevelProperty, .62f * level);
            sparkMaterial.SetFloat(ProgressProperty, finishProgress);
            sparkMaterial.SetFloat(LevelProperty, .77f * level);
        }

        private void BuildGrove()
        {
            var floor = new GeometryBuffer();
            floor.Quad(new Vector3(-52, -.025f, 1), new Vector3(-52, -.025f, 68),
                new Vector3(52, -.025f, 68), new Vector3(52, -.025f, 1), Tint(15, 24, 27));
            Place(forest, "Ground and horizon", floor, Flat(Tint(15, 24, 27)), Vector3.zero);

            var sky = new GeometryBuffer();
            Vector3 bl = new Vector3(-110f, -3f, 64f);
            Vector3 tl = new Vector3(-110f, 60f, 64f);
            Vector3 tr = new Vector3(110f, 60f, 64f);
            Vector3 br = new Vector3(110f, -3f, 64f);
            sky.Quad(bl, tl, tr, br, Tint(31, 47, 58), Tint(10, 17, 34));
            Place(forest, "Night sky", sky, Tissue(queue: 2900), Vector3.zero);

            var random = new System.Random(28402);
            for (int layer = 0; layer < 3; layer++)
            {
                var silhouettes = new GeometryBuffer();
                Color color = layer == 0 ? Tint(20, 36, 42) : layer == 1 ? Tint(12, 27, 33) : Tint(9, 21, 28);
                int count = layer == 2 ? 12 : 27;
                float span = layer == 2 ? 40f : 81f;
                for (int i = 0; i < count; i++)
                {
                    float x = Mathf.Lerp(-span / 2f, span / 2f, i / (count - 1f)) + Between(random, -.8f, .8f);
                    if (layer == 2 && Mathf.Abs(x) < 7.2f) continue;
                    float z = (layer == 0 ? 46f : layer == 1 ? 31f : 14f) + Between(random, -3.5f, 4.4f);
                    float size = Between(random, 3.6f, 8.4f) * (layer == 2 ? .77f : 1f);
                    AddPine(silhouettes, new Vector3(x, -.04f, z), size, color);
                }
                Place(forest, "Still forest layer " + layer, silhouettes, Flat(color), Vector3.zero);
            }

            Material haze = Sprite(WithAlpha(Tint(27, 71, 74), .22f));
            haze.renderQueue = 2950;
            PlaceSprite(forest, "Quiet clearing", haze, new Vector3(0f, 3.5f, 20f), new Vector3(15f, 10f, 1f));
            AddUnderstory(random, -1f);
            AddUnderstory(random, 1f);
        }

        private void AddUnderstory(System.Random random, float side)
        {
            var grass = new GeometryBuffer();
            Color color = Tint(19, 30, 34);
            for (int patch = 0; patch < 15; patch++)
            {
                float z = Between(random, 3.0f, 14f);
                float x = side * z * Between(random, .36f, .85f);
                for (int blade = 0; blade < 9; blade++)
                {
                    Vector3 point = P(x + Between(random, -.41f, .41f), 0f, z + Between(random, -.31f, .31f));
                    Vector3 tip = point + P(Between(random, -.24f, .24f), Between(random, .16f, .47f), .08f);
                    grass.Triangle(point, tip, point + Vector3.right * .065f, color);
                }
            }
            Place(forest, "Still grass at clearing edge", grass, Flat(color), Vector3.zero);
        }

        private void BuildTree()
        {
            Material shellMaterial = Tissue();
            veinMaterial = Tissue(queue: 3001);
            veinMaterial.SetColor(VeinColorProperty, Gold);
            leafMaterial = Tissue(queue: 3002);
            var shell = new GeometryBuffer();
            var nerves = new GeometryBuffer();
            trunkPath = new[] { P(0, .05f), P(-.23f, 1.45f, .03f), P(-.02f, 2.85f, -.17f),
                P(.18f, 4.18f, .08f), P(.02f, 5.45f, .15f), P(.38f, 6.81f, .22f),
                P(.17f, 8.09f, .23f), P(.28f, TreeHeight, .30f) };
            AddLimb(shell, nerves, trunkPath, .62f, .014f, .32f);

            var crowns = new[]
            {
                new[] { P(-.05f,2.76f,-.05f), P(-1.24f,3.88f,-.29f), P(-2.52f,4.37f,-.38f), P(-3.85f,5.21f,-.20f), P(-4.63f,6.21f,.33f) },
                new[] { P(.10f,3.34f,.21f), P(1.38f,3.90f,.32f), P(2.57f,4.33f,.46f), P(4.01f,5.48f,.35f), P(4.87f,6.28f,.73f) },
                new[] { P(.12f,4.28f,.14f), P(-.95f,5.36f,.50f), P(-2.21f,6.18f,.91f), P(-3.14f,7.13f,1.05f), P(-3.63f,7.73f,.96f) },
                new[] { P(.03f,4.92f,-.22f), P(1.35f,5.68f,-.36f), P(2.65f,6.28f,-.70f), P(3.25f,7.32f,-.61f), P(3.90f,8.10f,-.24f) },
                new[] { P(.12f,5.57f,.12f), P(-.62f,6.52f,-.78f), P(-1.48f,7.48f,-1.11f), P(-1.90f,8.36f,-.96f) },
                new[] { P(.36f,6.45f,.32f), P(.99f,7.28f,1.14f), P(1.53f,8.05f,1.47f), P(1.74f,8.73f,1.52f) }
            };
            var random = new System.Random(17184);
            for (int i = 0; i < crowns.Length; i++)
            {
                Vector3[] branch = crowns[i];
                float radius = .27f - i * .021f;
                AddLimb(shell, nerves, branch, radius, .013f, .37f);
                AddCluster(branch[branch.Length - 1], 1.31f, random);
                Vector3 fork = branch[2];
                float side = Mathf.Sign(fork.x);
                var offshoot = new[] { fork, fork + P(side * .28f, .76f, i % 2 == 0 ? -.75f : .57f),
                    fork + P(side * 1.04f, 1.32f, i % 2 == 0 ? -1.12f : .93f) };
                AddLimb(shell, nerves, offshoot, radius * .52f, .009f, .40f);
                AddCluster(offshoot[2], .90f, random);
            }
            AddCluster(trunkPath[trunkPath.Length - 1], 1.23f, random);

            for (int i = 0; i < 12; i++)
            {
                float angle = i * Mathf.PI / 6f + Between(random, -.10f, .13f);
                Vector3 radial = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                Vector3 drift = new Vector3(-radial.z, 0f, radial.x) * Between(random, -.53f, .63f);
                float reach = Between(random, 3.6f, 6.55f);
                var root = new[] { radial * .23f + Vector3.up * .68f,
                    radial * 1.0f + drift * .28f + Vector3.up * .32f,
                    radial * (reach * .63f) + drift * 1.33f + Vector3.up * .10f,
                    radial * reach + drift * .44f + Vector3.up * .043f };
                AddLimb(shell, nerves, root, Between(random, .18f, .31f), .012f, .47f);
                Vector3 fork = root[2];
                var side = new[] { fork, fork + radial * .78f + drift * 1.9f - Vector3.up * .047f,
                    fork + radial * 1.53f + drift * 2.39f - Vector3.up * .062f };
                AddLimb(shell, nerves, side, .072f, .008f, .51f);
            }
            Place(tree, "Translucent root and trunk tissue", shell, shellMaterial, Vector3.zero);
            Place(tree, "Luminous branch veins", nerves, veinMaterial, Vector3.zero);

            BuildFlowLights();
        }

        private void BuildFlowLights()
        {
            Shader shader = Resources.Load<Shader>("StudyFlowGlow");
            lightMaterial = FlowLight(shader, 0);
            coreMaterial = FlowLight(shader, 0);
            rippleMaterial = FlowLight(shader, 1);
            sparkMaterial = FlowLight(shader, 2);

            movingLight = Child(tree, "Traveling gold light", Vector3.zero);
            PlaceSprite(movingLight, "Soft halo", lightMaterial, Vector3.zero, new Vector3(2.20f, 1.26f, 1f));
            PlaceSprite(movingLight, "Bright center", coreMaterial, Vector3.zero, new Vector3(.71f, 1f, 1f));

            endpointGlow = Child(tree, "Endpoint glow", Vector3.zero);
            // A shallow ellipse stays above the ground even at the lower endpoint.
            Vector3 endpointSize = new Vector3(4f, 1.18f, 1f);
            PlaceSprite(endpointGlow, "Expanding gold ring", rippleMaterial, Vector3.zero, endpointSize);
            PlaceSprite(endpointGlow, "Golden sparks", sparkMaterial, Vector3.zero, endpointSize);
        }

        private Material FlowLight(Shader shader, int shape)
        {
            var material = new Material(shader) { color = Gold, mainTexture = haloTexture };
            material.SetFloat(ShapeProperty, shape);
            materials.Add(material);
            return material;
        }

        private void AddCluster(Vector3 anchor, float radius, System.Random random)
        {
            var leaves = new GeometryBuffer();
            for (int i = 0; i < 67; i++)
            {
                float angle = i * 2.39996f;
                float spread = radius * Mathf.Sqrt((i + .3f) / 67f);
                var point = new Vector3(Mathf.Cos(angle) * spread * 1.23f, Mathf.Sin(angle) * spread * .59f + .19f,
                    Between(random, -.58f, .58f) * radius);
                float size = Between(random, .17f, .41f) * radius;
                var axis = Quaternion.Euler(Between(random, -38f, 38f), Between(random, -42f, 42f),
                    Between(random, -73f, 73f));
                Color color = Color.Lerp(Tint(35, 107, 103), Tint(91, 171, 139), (float)random.NextDouble());
                color.a = Between(random, .37f, .65f);
                Vector3 a = point + axis * Vector3.down * size * .74f;
                Vector3 b = point + axis * Vector3.left * size * .51f;
                Vector3 c = point + axis * Vector3.up * size * .93f;
                Vector3 d = point + axis * Vector3.right * size * .45f;
                leaves.Quad(a, b, c, d, color);
                leaves.Quad(a, d, c, b, color);
            }
            Place(tree, "Canopy leaves", leaves, leafMaterial, anchor);
        }

        private static void AddLimb(GeometryBuffer shell, GeometryBuffer veins, Vector3[] points,
            float startRadius, float endRadius, float veinFraction)
        {
            AddTube(shell, points, startRadius, endRadius, WithAlpha(Tint(64, 136, 128), .49f), 10);
            AddTube(veins, points, startRadius * veinFraction, endRadius * .71f,
                WithAlpha(Tint(112, 198, 163), .79f), 7);
        }

        private static void AddTube(GeometryBuffer mesh, Vector3[] points, float startRadius, float endRadius,
            Color color, int sides)
        {
            int segments = (points.Length - 1) * 5;
            int first = mesh.Vertices.Count;
            for (int ring = 0; ring <= segments; ring++)
            {
                float t = ring / (float)segments;
                Vector3 centre = Sample(points, t);
                Vector3 tangent = (Sample(points, Mathf.Min(1f, t + .02f)) - Sample(points, Mathf.Max(0f, t - .02f))).normalized;
                Vector3 width = Vector3.Cross(tangent, Mathf.Abs(tangent.z) > .91f ? Vector3.up : Vector3.forward).normalized;
                Vector3 cross = Vector3.Cross(width, tangent);
                float radius = Mathf.Lerp(startRadius, endRadius, Mathf.Pow(t, .73f));
                for (int side = 0; side < sides; side++)
                {
                    float angle = side * Mathf.PI * 2f / sides;
                    Vector3 offset = radius * (Mathf.Cos(angle) * width + Mathf.Sin(angle) * cross);
                    mesh.Add(centre + offset, color);
                    if (ring == segments) continue;
                    int a = first + ring * sides + side;
                    int b = first + ring * sides + (side + 1) % sides;
                    mesh.Face(a, a + sides, b);
                    mesh.Face(b, a + sides, b + sides);
                }
            }
        }

        private static Vector3 Sample(Vector3[] points, float t)
        {
            float scaled = t * (points.Length - 1);
            int i = Mathf.Min((int)scaled, points.Length - 2);
            float u = scaled - i;
            Vector3 a = points[Mathf.Max(0, i - 1)];
            Vector3 b = points[i];
            Vector3 c = points[i + 1];
            Vector3 d = points[Mathf.Min(points.Length - 1, i + 2)];
            return .5f * ((2 * b) + (c - a) * u + (2 * a - 5 * b + 4 * c - d) * u * u +
                (3 * b - a - 3 * c + d) * u * u * u);
        }

        private Vector3 AtHeight(float y)
        {
            for (int i = 1; i < trunkPath.Length; i++)
                if (y <= trunkPath[i].y)
                    return Vector3.Lerp(trunkPath[i - 1], trunkPath[i], Mathf.InverseLerp(trunkPath[i - 1].y, trunkPath[i].y, y));
            return trunkPath[trunkPath.Length - 1];
        }

        private static void AddPine(GeometryBuffer mesh, Vector3 point, float height, Color color)
        {
            for (int tier = 0; tier < 4; tier++)
            {
                float y = height * (.14f + .163f * tier);
                float radius = height * (.26f - .048f * tier);
                Vector3 p = point + Vector3.up * y;
                Vector3 top = p + Vector3.up * height * .37f;
                const int sides = 7;
                for (int i = 0; i < sides; i++)
                {
                    float a = i * Mathf.PI * 2f / sides;
                    float b = (i + 1) * Mathf.PI * 2f / sides;
                    mesh.Triangle(p + radius * new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)), top,
                        p + radius * new Vector3(Mathf.Cos(b), 0, Mathf.Sin(b)), color);
                }
            }
        }

        private Transform PlaceSprite(Transform parent, string name, Material material, Vector3 position, Vector3 scale)
        {
            var shape = new GeometryBuffer();
            shape.Quad(P(-.5f, -.5f), P(-.5f, .5f), P(.5f, .5f), P(.5f, -.5f), Color.white);
            Transform result = Place(parent, name, shape, material, position);
            result.GetComponent<MeshFilter>().sharedMesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            result.localScale = scale;
            return result;
        }

        private Transform Place(Transform parent, string name, GeometryBuffer buffer, Material material, Vector3 position)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(buffer.Vertices);
            mesh.SetTriangles(buffer.Indices, 0);
            mesh.SetColors(buffer.Colors);
            mesh.RecalculateNormals();
            meshes.Add(mesh);
            Transform result = Child(parent, name, position);
            result.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = result.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return result;
        }

        private Texture2D MakeHalo()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                { name = "Tree light falloff", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = 2f * x / (size - 1f) - 1f;
                    float v = 2f * y / (size - 1f) - 1f;
                    float k = Mathf.Max(0f, 1f - u * u - v * v);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255 * k * k * k));
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private Material Flat(Color color)
        {
            var material = new Material(surfaceShader) { color = color };
            if (material.HasProperty(EmissionProperty))
            {
                material.color = Color.black;
                material.SetColor(EmissionProperty, color.linear);
            }
            else material.color = color.linear;
            materials.Add(material);
            return material;
        }

        private Material Tissue(int queue = 3000)
        {
            var material = new Material(glowShader) { color = Color.white, renderQueue = queue };
            materials.Add(material);
            return material;
        }

        private Material Sprite(Color color)
        {
            if (spriteShader == null)
            {
                Material fallback = Tissue(3015);
                fallback.color = WithAlpha(color, color.a * .35f);
                return fallback;
            }
            var material = new Material(spriteShader) { color = color, mainTexture = haloTexture, renderQueue = 3015 };
            materials.Add(material);
            return material;
        }

        private static Transform Child(Transform parent, string name, Vector3 point)
        {
            Transform result = new GameObject(name).transform;
            result.SetParent(parent, false);
            result.localPosition = point;
            return result;
        }

        private static Vector3 P(float x, float y, float z = 0f) => new Vector3(x, y, z);
        private static Color Tint(byte r, byte g, byte b) => new Color32(r, g, b, 255);
        private static Color WithAlpha(Color color, float alpha) { color.a = alpha; return color; }
        private static float Between(System.Random random, float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());

        private void OnDestroy()
        {
            if (forest != null) Destroy(forest.gameObject);
            foreach (Mesh mesh in meshes) Destroy(mesh);
            foreach (Material material in materials) Destroy(material);
            if (haloTexture != null) Destroy(haloTexture);
        }

        private sealed class GeometryBuffer
        {
            internal readonly List<Vector3> Vertices = new List<Vector3>();
            internal readonly List<Color32> Colors = new List<Color32>();
            internal readonly List<int> Indices = new List<int>();

            internal void Add(Vector3 point, Color color) { Vertices.Add(point); Colors.Add(color.linear); }

            internal void Face(int a, int b, int c) { Indices.Add(a); Indices.Add(b); Indices.Add(c); }

            internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Color color)
            {
                int first = Vertices.Count;
                Add(a, color); Add(b, color); Add(c, color);
                Face(first, first + 1, first + 2);
            }

            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color) => Quad(a, b, c, d, color, color);

            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color bottom, Color top)
            {
                int first = Vertices.Count;
                Add(a, bottom); Add(b, top); Add(c, top); Add(d, bottom);
                Face(first, first + 1, first + 2); Face(first, first + 2, first + 3);
            }
        }
    }
}
