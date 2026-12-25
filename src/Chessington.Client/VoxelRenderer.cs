using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Chessington.Core;
using Chessington.Server.Net;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace Chessington.Client;

/// <summary>
/// First-person voxel renderer: textured world mesh, tile highlight frames and a pixel-font HUD.
/// </summary>
internal sealed class VoxelRenderer : IDisposable
{
    private const int FloatsPerVertex = 8; // pos(3) normal(3) uv(2)

    private GL? _gl;
    private uint _program;
    private uint _blockVao;
    private uint _blockVbo;
    private uint _highlightVao;
    private uint _highlightVbo;
    private uint _hudVao;
    private uint _hudVbo;
    private uint _blockTexture;
    private uint _fontTexture;
    private uint _iconTexture;
    private uint _logoTexture;
    private int _uViewProj;
    private int _uAtlas;
    private int _uTint;
    private int _uEmissive;
    private int _uLightViewProj;
    private int _uShadowMap;

    private const int ShadowMapSize = 2048;
    private uint _shadowFbo;
    private uint _shadowTexture;
    private uint _shadowProgram;
    private int _uShadowViewProj;

    private uint _particleProgram;
    private int _uParticleViewProj;
    private uint _particleVao;
    private uint _particleVbo;
    private readonly List<float> _particleVerts = new();
    private readonly List<float> _scratchVerts = new();

    private readonly List<float> _worldVerts = new();
    private int _worldVertexCount;

    private readonly List<(Vector4 Tint, List<float> Verts)> _highlightDraws = new();

    private readonly List<float> _hudVerts = new();
    private readonly List<HudBatch> _hudBatches = new();

    private readonly record struct HudBatch(Vector4 Tint, int First, int Count, bool UseIcons, bool UseLogo = false);

    private float _fbW = 1f;
    private float _fbH = 1f;
    private bool _framebufferResizeHooked;

    /// <summary>When true, the next overlay frame logs fine-grained CPU/GL substep timings.</summary>
    public bool LogThisFrame { get; set; }

    public void Initialize(IWindow window)
    {
        // Make Initialize safe to call again after a fullscreen/window mode switch:
        // release any previous GL objects first, then rebuild them on the current context.
        ReleaseGlResources();

        var gl = GL.GetApi(window);
        _gl = gl;
        ClientLog.Write($"[gl] vendor='{GlString(gl, StringName.Vendor)}' renderer='{GlString(gl, StringName.Renderer)}' version='{GlString(gl, StringName.Version)}' shadingLanguage='{GlString(gl, StringName.ShadingLanguageVersion)}'");

        try
        {
            ClientLog.Write($"[gl] maxTextureSize={gl.GetInteger(GetPName.MaxTextureSize)} maxViewportDims=({gl.GetInteger(GetPName.MaxViewportDims, 0)},{gl.GetInteger(GetPName.MaxViewportDims, 1)})");
        }
        catch (Exception ex)
        {
            ClientLog.Write($"[gl] info query failed: {ex.GetType().Name}: {ex.Message}");
        }

        _program = CreateProgram(gl);
        _uViewProj = gl.GetUniformLocation(_program, "uViewProj");
        _uAtlas = gl.GetUniformLocation(_program, "uAtlas");
        _uTint = gl.GetUniformLocation(_program, "uTint");
        _uEmissive = gl.GetUniformLocation(_program, "uEmissive");
        _uLightViewProj = gl.GetUniformLocation(_program, "uLightViewProj");
        _uShadowMap = gl.GetUniformLocation(_program, "uShadowMap");

        CreateVertexArray(gl, out _blockVao, out _blockVbo);
        CreateVertexArray(gl, out _highlightVao, out _highlightVbo);
        CreateVertexArray(gl, out _hudVao, out _hudVbo);

        _blockTexture = CreateTexture(gl, TextureAtlas.Build(), TextureAtlas.Width, TextureAtlas.Height);
        _fontTexture = CreateTexture(gl, PixelFont.BuildTexture(), PixelFont.Width, PixelFont.Height);
        _iconTexture = CreateTexture(gl, HudPieceIcons.BuildAtlas(), HudPieceIcons.AtlasWidth, HudPieceIcons.AtlasHeight, linear: true);
        _logoTexture = CreateTexture(gl, GameLogo.Build(), GameLogo.Width, GameLogo.Height);

        CreateShadowResources(gl);
        _shadowProgram = CreateProgram(gl, ShadowVertexShaderSource, ShadowFragmentShaderSource);
        _uShadowViewProj = gl.GetUniformLocation(_shadowProgram, "uViewProj");

        _particleProgram = CreateProgram(gl, ParticleVertexShaderSource, ParticleFragmentShaderSource);
        _uParticleViewProj = gl.GetUniformLocation(_particleProgram, "uViewProj");
        CreateParticleVertexArray(gl, out _particleVao, out _particleVbo);

        gl.UseProgram(_program);
        gl.Uniform1(_uAtlas, 0);

        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.CullFace);
        gl.CullFace(TriangleFace.Back);
        gl.FrontFace(FrontFaceDirection.Ccw);

        SetViewport(window);
        if (!_framebufferResizeHooked)
        {
            window.FramebufferResize += _ => SetViewport(window);
            _framebufferResizeHooked = true;
        }
    }

    /// <summary>
    /// Rebuilds all OpenGL resources for the current window/context and re-applies the viewport.
    /// Used after toggling fullscreen so the renderer always matches the new framebuffer resolution.
    /// </summary>
    public void Reinitialize(IWindow window)
    {
        ClientLog.Write($"[renderer] Reinitialize OpenGL fb={window.FramebufferSize.X}x{window.FramebufferSize.Y}");
        Initialize(window);
        ClientLog.Write($"[renderer] Reinitialize OpenGL DONE fb={window.FramebufferSize.X}x{window.FramebufferSize.Y}");
    }

    private void SetViewport(IWindow window)
    {
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return;

        _gl?.Viewport(0, 0, (uint)size.X, (uint)size.Y);
        ClientLog.Write($"[renderer] SetViewport {size.X}x{size.Y}");
    }

    public void Render(
        IWindow window,
        World world,
        Vector3 eye,
        Vector3 viewDirection,
        Piece? selectedPiece,
        WorldHit hover,
        bool hoverValidTarget,
        int minerals,
        int selectedSlot,
        bool mouseCaptured,
        int flashSlot,
        bool flashSuccess,
        float flashAmount,
        IReadOnlyList<Particle>? particles = null,
        string? banner = null,
        Vector4? bannerColor = null,
        string? teamLabel = null,
        float fovY = PlayerController.DefaultFovYDegrees * MathF.PI / 180f)
    {
        if (_gl is null)
            return;

        GL gl = _gl;
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return;

        long tStartFrame = Stopwatch.GetTimestamp();

        _fbW = size.X;
        _fbH = size.Y;

        Vector3 forward = Vector3.Normalize(viewDirection);
        Matrix4x4 view = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY);
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(fovY, _fbW / _fbH, 0.05f, 120f);
        Matrix4x4 viewProjection = view * projection;

        // Directional sun matching the shader's lightDir, framed around the whole floor.
        Vector3 sunDir = Vector3.Normalize(new Vector3(0.45f, 1.0f, 0.35f));
        Vector3 sunTarget = new(7f, 0f, 7f);
        Matrix4x4 lightView = Matrix4x4.CreateLookAt(sunTarget + sunDir * 30f, sunTarget, Vector3.UnitY);
        Matrix4x4 lightProjection = Matrix4x4.CreateOrthographic(22f, 22f, 1f, 60f);
        Matrix4x4 lightViewProjection = lightView * lightProjection;

        BuildWorldMesh(world);
        BuildHighlights(world, selectedPiece, hover, hoverValidTarget);
        BuildHud(minerals, selectedSlot, selectedPiece, mouseCaptured, flashSlot, flashSuccess, flashAmount, _fbW, _fbH,
            banner, bannerColor ?? new Vector4(1f, 0.90f, 0.45f, 1f), teamLabel);
        long tBuild = Stopwatch.GetTimestamp();
        UploadList(gl, _blockVbo, _worldVerts);
        long tUploadWorld = Stopwatch.GetTimestamp();

        // ----- Shadow depth pass (sun's point of view) -----
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        gl.Viewport(0, 0, ShadowMapSize, ShadowMapSize);
        gl.Enable(EnableCap.DepthTest);
        gl.DepthMask(true);
        gl.Disable(EnableCap.Blend);
        gl.Disable(EnableCap.CullFace);
        gl.Clear(ClearBufferMask.DepthBufferBit);

        gl.UseProgram(_shadowProgram);
        SetMatrixUniform(gl, _uShadowViewProj, lightViewProjection);
        gl.BindVertexArray(_blockVao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)_worldVertexCount);

        // ----- Main framebuffer -----
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        gl.Viewport(0, 0, (uint)size.X, (uint)size.Y);
        gl.ClearColor(0.52f, 0.74f, 0.95f, 1f);
        gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        // ----- World pass -----
        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.CullFace);
        gl.Disable(EnableCap.Blend);

        gl.UseProgram(_program);
        gl.Uniform1(_uAtlas, 0);
        gl.Uniform1(_uShadowMap, 1);
        gl.ActiveTexture(TextureUnit.Texture1);
        gl.BindTexture(TextureTarget.Texture2D, _shadowTexture);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _blockTexture);
        gl.Uniform4(_uTint, 1f, 1f, 1f, 1f);
        gl.Uniform1(_uEmissive, 0f);
        SetMatrixUniform(gl, _uViewProj, viewProjection);
        SetMatrixUniform(gl, _uLightViewProj, lightViewProjection);

        gl.BindVertexArray(_blockVao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)_worldVertexCount);
        long tMain = Stopwatch.GetTimestamp();

        // ----- Highlight boxes (unlit tinted bars) -----
        gl.Uniform1(_uEmissive, 1f);
        foreach (var (tint, verts) in _highlightDraws)
        {
            if (verts.Count == 0)
                continue;

            UploadList(gl, _highlightVbo, verts);
            gl.Uniform4(_uTint, tint.X, tint.Y, tint.Z, tint.W);
            gl.BindVertexArray(_highlightVao);
            gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)(verts.Count / FloatsPerVertex));
        }

        long tHighlights = Stopwatch.GetTimestamp();

        // ----- Particles (mining chips, extraction / capture bursts) -----
        if (particles is { Count: > 0 })
            RenderParticles(gl, particles, viewProjection, forward);
        long tParticles = Stopwatch.GetTimestamp();

        // ----- HUD pass -----
        if (_hudVerts.Count > 0)
        {
            gl.UseProgram(_program);
            gl.Disable(EnableCap.DepthTest);
            gl.Disable(EnableCap.CullFace);
            gl.Enable(EnableCap.Blend);
            gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

            gl.ActiveTexture(TextureUnit.Texture0);
            gl.Uniform1(_uEmissive, 1f);
            SetMatrixUniform(gl, _uViewProj, Matrix4x4.Identity);

            UploadList(gl, _hudVbo, _hudVerts);
            gl.BindVertexArray(_hudVao);

            bool iconBound = false;
            gl.BindTexture(TextureTarget.Texture2D, _fontTexture);
            foreach (HudBatch batch in _hudBatches)
            {
                if (batch.UseIcons != iconBound)
                {
                    iconBound = batch.UseIcons;
                    gl.BindTexture(TextureTarget.Texture2D, iconBound ? _iconTexture : _fontTexture);
                }

                gl.Uniform4(_uTint, batch.Tint.X, batch.Tint.Y, batch.Tint.Z, batch.Tint.W);
                gl.DrawArrays(PrimitiveType.Triangles, batch.First, (uint)batch.Count);
            }

            gl.Disable(EnableCap.Blend);
            gl.Enable(EnableCap.DepthTest);
            gl.Enable(EnableCap.CullFace);
        }

        gl.BindVertexArray(0);

        long tEndFrame = Stopwatch.GetTimestamp();
        double frameMs = (tEndFrame - tStartFrame) * 1000.0 / Stopwatch.Frequency;
        if (LogThisFrame || frameMs > 50.0)
        {
            double F(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency;
            ClientLog.Write($"[render] WorldFrame total={frameMs:0.0}ms build={F(tStartFrame, tBuild):0.0} uploadWorld={F(tBuild, tUploadWorld):0.0} shadow+main={F(tUploadWorld, tMain):0.0} highlights={F(tMain, tHighlights):0.0} particles={F(tHighlights, tParticles):0.0} hud={F(tParticles, tEndFrame):0.0} worldVerts={_worldVertexCount} hudVerts={_hudVerts.Count / FloatsPerVertex} fb={size.X}x{size.Y}");
        }
    }

    // ------------------------------------------------------------------ world mesh

    private void BuildWorldMesh(World world)
    {
        _worldVerts.Clear();

        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                if (BoardGeometry.InBoard(x, z))
                {
                    // a1 is dark; rank 1 is the highest Z on the board.
                    bool dark = ((x - BoardGeometry.BoardMin) + (BoardGeometry.BoardMax - z)) % 2 == 0;
                    BlockTexture top = dark ? BlockTexture.DarkTile : BlockTexture.LightTile;
                    AddCube(_worldVerts, x + 0.5f, -0.3f, z + 0.5f, 1f, 0.3f, 1f, top, BlockTexture.StoneSide);

                    int minerals = world.MineralsAt(x, z);
                    if (minerals > 0)
                    {
                        float height = Rules.MineralHeight(minerals);
                        AddCube(_worldVerts, x + 0.5f, 0f, z + 0.5f, 1f, height, 1f, BlockTexture.DiamondOre, BlockTexture.DiamondOre);
                    }
                }
                else
                {
                    AddCube(_worldVerts, x + 0.5f, -0.3f, z + 0.5f, 1f, 0.3f, 1f, BlockTexture.GrassTop, BlockTexture.GrassSide);
                }
            }
        }

        foreach (Piece piece in world.Pieces)
            AddPiece(_worldVerts, world, piece);

        _worldVertexCount = _worldVerts.Count / FloatsPerVertex;
    }

    private void AddPiece(List<float> verts, World world, Piece piece)
    {
        float cx = piece.RenderX + 0.5f;
        float cz = piece.RenderZ + 0.5f;
        float baseY = WorldQuery.PieceBaseHeight(world, piece) + piece.RenderYOffset;
        BlockTexture wool = piece.Team == Team.White ? BlockTexture.WhiteWool : BlockTexture.BlackWool;

        if (piece.Kind == PieceKind.Pawn)
        {
            // Turned 3D pawn: rounded base, stem, collar and ball head; exactly 1.0 tall like a full mineral block.
            if (piece.State == PawnState.Mining)
            {
                // Quick "chopping" animation while mining: squash down + stretch out, lunge toward the patch.
                float phase = (float)piece.MineTimer * MathF.Tau * 2.5f;
                float press = 0.5f + 0.5f * MathF.Sin(phase); // 0..1
                float sy = 1f - 0.10f * press;
                float sxz = 1f + 0.075f * press;

                float lungeX = Math.Clamp(piece.TargetX - piece.X, -1, 1) * 0.10f * press;
                float lungeZ = Math.Clamp(piece.TargetZ - piece.Z, -1, 1) * 0.10f * press;
                float centerX = cx + lungeX;
                float centerZ = cz + lungeZ;

                _scratchVerts.Clear();
                AddLathe(_scratchVerts, PawnLatheProfile, centerX, baseY, centerZ, 24, 1.0f, wool);
                for (int i = 0; i + 7 < _scratchVerts.Count; i += 8)
                {
                    _scratchVerts[i] = centerX + (_scratchVerts[i] - centerX) * sxz;
                    _scratchVerts[i + 1] = baseY + (_scratchVerts[i + 1] - baseY) * sy;
                    _scratchVerts[i + 2] = centerZ + (_scratchVerts[i + 2] - centerZ) * sxz;
                    // Keep normals roughly consistent with the squeezed shape.
                    _scratchVerts[i + 4] /= MathF.Max(sy, 0.5f);
                }

                verts.AddRange(_scratchVerts);
                return;
            }

            AddLathe(verts, PawnLatheProfile, cx, baseY, cz, 24, 1.0f, wool);
            return;
        }

        if (piece.Kind == PieceKind.Knight)
        {
            // Side-on profile like the classic chess knight icon (muzzle pointing left for its owner).
            AddKnight(verts, cx, baseY, cz, piece.Team == Team.White ? -1f : 1f, wool);
            return;
        }

        if (piece.Kind == PieceKind.Bishop)
        {
            // Smooth mitre, ball finial, rounded base; slash sits upper-right from its owner's view.
            AddBishop(verts, cx, baseY, cz, piece.Team == Team.White ? 1f : -1f, wool);
            return;
        }

        if (piece.Kind == PieceKind.Rook)
        {
            // Real 3D castle tower: revolved round base/body/turret with merlons around the rim.
            AddRook(verts, cx, baseY, cz, wool);
            return;
        }

        if (piece.Kind == PieceKind.Queen)
        {
            // Turned crown: lathed body + cup with eight ball-tipped coronet points, 1.35 tall like the rook.
            AddQueen(verts, cx, baseY, cz, wool);
            return;
        }

        float height = Rules.HeightOf(piece.Kind);
        AddCube(verts, cx, baseY, cz, 0.62f, height * 0.72f, 0.62f, wool, wool);
        AddCube(verts, cx, baseY + height * 0.72f, cz, 0.46f, height * 0.28f, 0.46f, wool, wool);
    }

    /// <summary>
    /// Pawn turned profile: (radius, height) from bottom center up to top center.
    /// Rounded plinth, narrow stem, flared collar and ball head; total height exactly 1.0
    /// (same as an untouched mineral patch, so both are jumpable one-block obstacles).
    /// </summary>
    internal static readonly Vector2[] PawnLatheProfile =
    {
        new(0.000f, 0.000f),
        new(0.250f, 0.000f),
        new(0.300f, 0.020f), // rounded foot
        new(0.320f, 0.055f),
        new(0.320f, 0.100f),
        new(0.300f, 0.140f),
        new(0.255f, 0.170f), // base top
        new(0.200f, 0.190f), // cove into stem
        new(0.165f, 0.220f),
        new(0.150f, 0.290f), // stem
        new(0.145f, 0.360f),
        new(0.155f, 0.430f), // collar rising
        new(0.200f, 0.495f), // collar flare
        new(0.225f, 0.530f), // collar rim
        new(0.190f, 0.560f), // neck under head
        new(0.150f, 0.575f), // narrowest
        new(0.170f, 0.600f), // ball head starts
        new(0.215f, 0.650f),
        new(0.235f, 0.720f), // head widest
        new(0.230f, 0.790f),
        new(0.205f, 0.855f),
        new(0.165f, 0.910f),
        new(0.110f, 0.955f),
        new(0.055f, 0.985f),
        new(0.000f, 1.000f), // top center
    };

    /// <summary>
    /// Rook turned profile: (radius, height) from the bottom center, up the outside,
    /// to the top center of the crenel floor. Revolved 360 degrees into a round tower.
    /// </summary>
    private static readonly Vector2[] RookLatheProfile =
    {
        new(0.000f, 0.000f), // bottom center
        new(0.340f, 0.000f),
        new(0.405f, 0.030f), // rounded foot
        new(0.440f, 0.080f),
        new(0.440f, 0.150f),
        new(0.420f, 0.215f),
        new(0.370f, 0.270f), // base shoulder
        new(0.315f, 0.310f), // base top meets tower body
        new(0.305f, 0.390f), // tapered tower body
        new(0.292f, 0.530f),
        new(0.280f, 0.680f),
        new(0.272f, 0.790f), // body top / collar
        new(0.288f, 0.820f), // collar flaring outward
        new(0.325f, 0.850f),
        new(0.355f, 0.885f),
        new(0.372f, 0.930f), // flared turret wall
        new(0.378f, 0.990f),
        new(0.378f, 1.060f), // outer rim / crenel floor
        new(0.240f, 1.060f), // flat parapet floor
        new(0.000f, 1.060f), // top center
    };

    private const float RookCrenelFloor = 1.060f;
    private const float RookMerlonTop = 1.350f;
    private const float RookRimInner = 0.235f;
    private const float RookRimOuter = 0.378f;
    private const int RookSides = 32;
    private const int RookMerlons = 8;

    private static void AddRook(List<float> verts, float cx, float baseY, float cz, BlockTexture wool)
    {
        // Revolved base + body + turret up to the crenel floor.
        AddLathe(verts, RookLatheProfile, cx, baseY, cz, RookSides, 1.35f, wool);

        // Parapet: eight raised merlons around the rim; the gaps between them are the crenels.
        float period = MathF.Tau / RookMerlons;
        float halfSpan = period * 0.29f; // ~13 degrees each side of the merlon center
        for (int k = 0; k < RookMerlons; k++)
        {
            float center = k * period;
            AddArcBlock(
                verts, cx, cz,
                RookRimInner, RookRimOuter,
                baseY + RookCrenelFloor, baseY + RookMerlonTop,
                center - halfSpan, center + halfSpan, 2, wool);
        }
    }

    /// <summary>
    /// Revolves a (radius, height) profile around the vertical axis through (cx, cz).
    /// Profile runs from bottom center up the outside to top center; caps collapse to triangle fans.
    /// </summary>
    private static void AddLathe(
        List<float> verts, Vector2[] profile,
        float cx, float baseY, float cz,
        int sides, float heightForUv, BlockTexture texture)
    {
        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(texture);
        (float U, float V) Uv(float u, float v) => (tu0 + u * (tu1 - tu0), tv0 + v * (tv1 - tv0));

        for (int p = 0; p < profile.Length - 1; p++)
        {
            float ra = profile[p].X;
            float ya = baseY + profile[p].Y;
            float rb = profile[p + 1].X;
            float yb = baseY + profile[p + 1].Y;

            if (ra <= 1e-5f && rb <= 1e-5f)
                continue;

            float va = Math.Clamp(profile[p].Y / heightForUv, 0f, 1f);
            float vb = Math.Clamp(profile[p + 1].Y / heightForUv, 0f, 1f);

            for (int s = 0; s < sides; s++)
            {
                float a0 = (float)s / sides * MathF.Tau;
                float a1 = (float)(s + 1) / sides * MathF.Tau;
                float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
                float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);

                Vector3 A0 = new(cx + ra * c0, ya, cz + ra * s0);
                Vector3 A1 = new(cx + ra * c1, ya, cz + ra * s1);
                Vector3 B0 = new(cx + rb * c0, yb, cz + rb * s0);
                Vector3 B1 = new(cx + rb * c1, yb, cz + rb * s1);

                float u0 = (float)s / sides;
                float u1 = (float)(s + 1) / sides;
                (float U, float V) uvA0 = Uv(u0, va);
                (float U, float V) uvA1 = Uv(u1, va);
                (float U, float V) uvB0 = Uv(u0, vb);
                (float U, float V) uvB1 = Uv(u1, vb);

                if (ra <= 1e-5f)
                {
                    // Bottom cap fan at an axis point.
                    Vector3 n = SafeNormalize(Vector3.Cross(B0 - A0, B1 - A0));
                    AddTriangle(verts, A0, B0, B1, n, uvA0, uvB0, uvB1);
                }
                else if (rb <= 1e-5f)
                {
                    // Top cap fan at an axis point.
                    Vector3 n = SafeNormalize(Vector3.Cross(B0 - A0, A1 - A0));
                    AddTriangle(verts, A0, B0, A1, n, uvA0, uvB0, uvA1);
                }
                else
                {
                    Vector3 n = SafeNormalize(Vector3.Cross(B0 - A0, B1 - A0));
                    AddQuad(verts, A0, B0, B1, A1, n, uvA0, uvB0, uvB1, uvA1);
                }
            }
        }
    }

    /// <summary>
    /// Curved wedge block between two angles: a merlon of the parapet (outer/inner curved faces,
    /// top face and two flat side faces). Sits on yBottom; bottom face is omitted.
    /// </summary>
    private static void AddArcBlock(
        List<float> verts, float cx, float cz,
        float rInner, float rOuter, float yBottom, float yTop,
        float angleStart, float angleEnd, int arcSegments,
        BlockTexture texture)
    {
        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(texture);
        (float U, float V) Uv(float u, float v) => (tu0 + u * (tu1 - tu0), tv0 + v * (tv1 - tv0));

        for (int s = 0; s < arcSegments; s++)
        {
            float a0 = angleStart + (angleEnd - angleStart) * s / arcSegments;
            float a1 = angleStart + (angleEnd - angleStart) * (s + 1) / arcSegments;
            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
            float u0 = (float)s / arcSegments;
            float u1 = (float)(s + 1) / arcSegments;

            // Outer curved face (radial outward).
            Vector3 oBtm0 = new(cx + rOuter * c0, yBottom, cz + rOuter * s0);
            Vector3 oTop0 = new(cx + rOuter * c0, yTop, cz + rOuter * s0);
            Vector3 oTop1 = new(cx + rOuter * c1, yTop, cz + rOuter * s1);
            Vector3 oBtm1 = new(cx + rOuter * c1, yBottom, cz + rOuter * s1);
            Vector3 nOut = SafeNormalize(Vector3.Cross(oTop0 - oBtm0, oTop1 - oBtm0));
            AddQuad(verts, oBtm0, oTop0, oTop1, oBtm1, nOut,
                Uv(u0, 0f), Uv(u0, 1f), Uv(u1, 1f), Uv(u1, 0f));

            // Inner curved face (radial inward, reversed winding).
            Vector3 iBtm0 = new(cx + rInner * c0, yBottom, cz + rInner * s0);
            Vector3 iTop0 = new(cx + rInner * c0, yTop, cz + rInner * s0);
            Vector3 iTop1 = new(cx + rInner * c1, yTop, cz + rInner * s1);
            Vector3 iBtm1 = new(cx + rInner * c1, yBottom, cz + rInner * s1);
            AddQuad(verts, iBtm0, iBtm1, iTop1, iTop0, -nOut,
                Uv(u0, 0f), Uv(u1, 0f), Uv(u1, 1f), Uv(u0, 1f));

            // Top face.
            AddQuad(verts, iTop0, iTop1, oTop1, oTop0, Vector3.UnitY,
                Uv(0f, u0), Uv(0f, u1), Uv(1f, u1), Uv(1f, u0));
        }

        // Flat side faces at the true ends of the wedge (the crenel walls).
        float cs0 = MathF.Cos(angleStart), ss0 = MathF.Sin(angleStart);
        Vector3 sInBtm = new(cx + rInner * cs0, yBottom, cz + rInner * ss0);
        Vector3 sInTop = new(cx + rInner * cs0, yTop, cz + rInner * ss0);
        Vector3 sOutTop = new(cx + rOuter * cs0, yTop, cz + rOuter * ss0);
        Vector3 sOutBtm = new(cx + rOuter * cs0, yBottom, cz + rOuter * ss0);
        AddQuad(verts, sInBtm, sInTop, sOutTop, sOutBtm, new Vector3(ss0, 0f, -cs0),
            Uv(0f, 0f), Uv(0f, 1f), Uv(1f, 1f), Uv(1f, 0f));

        float cs1 = MathF.Cos(angleEnd), ss1 = MathF.Sin(angleEnd);
        Vector3 eInBtm = new(cx + rInner * cs1, yBottom, cz + rInner * ss1);
        Vector3 eOutBtm = new(cx + rOuter * cs1, yBottom, cz + rOuter * ss1);
        Vector3 eOutTop = new(cx + rOuter * cs1, yTop, cz + rOuter * ss1);
        Vector3 eInTop = new(cx + rInner * cs1, yTop, cz + rInner * ss1);
        AddQuad(verts, eInBtm, eOutBtm, eOutTop, eInTop, new Vector3(-ss1, 0f, cs1),
            Uv(0f, 0f), Uv(1f, 0f), Uv(1f, 1f), Uv(0f, 1f));
    }

    private static Vector3 SafeNormalize(Vector3 v)
    {
        float len = v.Length();
        return len > 1e-8f ? v / len : Vector3.UnitY;
    }

    /// <summary>
    /// Queen body turned profile: (radius, height) from bottom center up the outside to top center.
    /// Rounded plinth, slender stem, flared crown cup with a rolled rim. Body height 0.90;
    /// the coronet spikes and balls bring the whole piece to 1.35 (same as the rook).
    /// </summary>
    internal static readonly Vector2[] QueenLatheProfile =
    {
        new(0.000f, 0.000f), // bottom center
        new(0.340f, 0.000f),
        new(0.405f, 0.028f), // rounded foot
        new(0.430f, 0.070f),
        new(0.430f, 0.125f),
        new(0.410f, 0.170f),
        new(0.360f, 0.200f),
        new(0.305f, 0.220f), // base top
        new(0.262f, 0.245f), // cove into stem
        new(0.238f, 0.280f), // waist
        new(0.226f, 0.340f),
        new(0.220f, 0.420f), // slender stem
        new(0.230f, 0.500f), // swell
        new(0.258f, 0.570f), // crown cup flaring
        new(0.298f, 0.640f),
        new(0.335f, 0.710f),
        new(0.360f, 0.780f), // cup rim outer
        new(0.360f, 0.830f),
        new(0.335f, 0.865f), // rolled lip
        new(0.290f, 0.885f),
        new(0.240f, 0.895f), // inner top edge
        new(0.000f, 0.900f), // flat top center
    };

    private const float QueenPointRadius = 0.300f;
    private const float QueenPointBaseY = 0.855f;
    private const float QueenTallTop = 1.350f;
    private const float QueenShortTop = 1.150f;

    /// <summary>
    /// Fully 3D queen: lathed plinth, slender stem and flared crown cup with eight coronet points
    /// around the rim — four tall inner points and four shorter outer ones, each capped with a ball
    /// finial (like the icon). Tall/short alternate and are symmetric front-to-back. 1.35 tall like the rook.
    /// </summary>
    private static void AddQueen(List<float> verts, float cx, float baseY, float cz, BlockTexture wool)
    {
        AddLathe(verts, QueenLatheProfile, cx, baseY, cz, 32, 0.90f, wool);

        for (int k = 0; k < 8; k++)
        {
            float angle = (k * 45f + 22.5f) * MathF.PI / 180f;
            // k%4 == 1 or 2 are the front/back inner pair in each half: those are the tall points.
            bool tall = k % 4 is 1 or 2;
            float px = cx + QueenPointRadius * MathF.Cos(angle);
            float pz = cz + QueenPointRadius * MathF.Sin(angle);

            float spikeTop = tall ? 1.210f : 1.045f;
            float spikeHeight = spikeTop - QueenPointBaseY;
            float ballRadius = tall ? 0.080f : 0.072f;
            float ballTop = tall ? QueenTallTop : QueenShortTop;
            float ballBottom = ballTop - 2f * ballRadius;

            AddCrownSpike(verts, px, baseY + QueenPointBaseY, pz, spikeHeight, wool);
            AddBall(verts, px, baseY + ballBottom, pz, ballRadius, wool);
        }
    }

    /// <summary>Tapered cone-like crown spike (revolved, 10 sides); base sits in the cup, tip in the ball.</summary>
    private static void AddCrownSpike(List<float> verts, float px, float baseY, float pz, float height, BlockTexture texture)
    {
        Vector2[] profile =
        {
            new(0.000f, 0.000f),
            new(0.066f, 0.000f),
            new(0.056f, height * 0.16f),
            new(0.038f, height * 0.52f),
            new(0.022f, height * 0.85f),
            new(0.000f, height),
        };
        AddLathe(verts, profile, px, baseY, pz, 10, height, texture);
    }

    /// <summary>Small revolved ball finial standing on its own bottom.</summary>
    private static void AddBall(List<float> verts, float px, float baseY, float pz, float radius, BlockTexture texture)
    {
        const int steps = 6;
        var profile = new Vector2[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            float theta = -MathF.PI * 0.5f + MathF.PI * i / steps;
            profile[i] = new Vector2(MathF.Max(0f, radius * MathF.Cos(theta)), radius + radius * MathF.Sin(theta));
        }

        AddLathe(verts, profile, px, baseY, pz, 12, radius * 2f, texture);
    }

    /// <summary>
    /// Knight foot: same turned plinth family as the rook (rounded disc, cove, flat top)
    /// so the horse chest grows out of a proper chess base.
    /// </summary>
    private static readonly Vector2[] KnightFootProfile =
    {
        new(0.000f, 0.000f),
        new(0.340f, 0.000f),
        new(0.405f, 0.028f),
        new(0.435f, 0.072f),
        new(0.435f, 0.130f),
        new(0.415f, 0.172f),
        new(0.360f, 0.202f),
        new(0.305f, 0.218f),
        new(0.000f, 0.218f),
    };

    /// <summary>
    /// Spine of the horse bust in its side plane (local X = right, Y = up, facing left):
    /// buried base -> chest -> leaning neck -> poll -> forehead -> muzzle -> nose.
    /// Each node also carries the in-plane half-width (R) and lateral half-thickness (RZ).
    /// </summary>
    private static readonly (float X, float Y, float R, float RZ)[] KnightSpine =
    {
        ( 0.030f, 0.140f, 0.250f, 0.268f), // buried in the plinth
        ( 0.040f, 0.300f, 0.255f, 0.275f), // chest
        ( 0.060f, 0.480f, 0.252f, 0.270f),
        ( 0.078f, 0.660f, 0.245f, 0.258f),
        ( 0.070f, 0.830f, 0.232f, 0.240f),
        ( 0.030f, 0.980f, 0.215f, 0.222f),
        (-0.035f, 1.080f, 0.198f, 0.205f), // poll / mane crest
        (-0.115f, 1.100f, 0.185f, 0.195f), // top of head
        (-0.195f, 1.050f, 0.172f, 0.185f), // forehead
        (-0.260f, 0.955f, 0.160f, 0.172f), // face
        (-0.315f, 0.845f, 0.142f, 0.152f),
        (-0.360f, 0.745f, 0.118f, 0.128f), // muzzle
        (-0.392f, 0.670f, 0.090f, 0.100f),
        (-0.410f, 0.625f, 0.050f, 0.060f), // nose tip
    };

    /// <summary>Mane crest (side plane): tufted outer edge along the back, inner edge buried in the neck.</summary>
    private static readonly Vector2[] KnightManeProfile =
    {
        new(0.325f, 0.580f),
        new(0.365f, 0.670f), // tuft 1
        new(0.318f, 0.740f),
        new(0.352f, 0.850f), // tuft 2
        new(0.292f, 0.920f),
        new(0.298f, 1.035f), // tuft 3
        new(0.225f, 1.085f),
        new(0.205f, 1.195f), // tuft 4 (top)
        new(0.105f, 1.245f),
        new(0.070f, 1.170f), // inner edge back down through the neck
        new(0.110f, 1.090f),
        new(0.160f, 1.020f),
        new(0.200f, 0.940f),
        new(0.215f, 0.860f),
        new(0.225f, 0.770f),
        new(0.225f, 0.670f),
        new(0.220f, 0.580f),
    };

    /// <summary>
    /// Fully 3D chess knight: lathed plinth foot plus a lofted superellipse horse bust swept
    /// along a curved spine (chest, leaning neck, poll, forehead, tapering muzzle), with a
    /// raised mane crest, two tapered ears and eyes. facingX = -1 faces west (White), +1 east (Black).
    /// </summary>
    private static void AddKnight(List<float> verts, float cx, float baseY, float cz, float facingX, BlockTexture wool)
    {
        float mirrorX = -facingX; // local design faces left (-X); White uses it as-is, Black mirrors

        // 1) Turned foot, same family as the rook plinth.
        AddLathe(verts, KnightFootProfile, cx, baseY, cz, 32, 0.218f, wool);

        // 2) Lofted horse body.
        const int subdiv = 4;
        const int ringSegs = 16;
        const float superExp = 2f / 2.6f; // rounded-rectangle cross-sections

        int ctrl = KnightSpine.Length;
        int ringCount = (ctrl - 1) * subdiv + 1;
        var centers = new Vector2[ringCount];
        var radii = new Vector2[ringCount]; // R, RZ

        int ring = 0;
        for (int i = 0; i < ctrl - 1; i++)
        {
            int i0 = Math.Max(i - 1, 0);
            int i1 = i;
            int i2 = i + 1;
            int i3 = Math.Min(i + 2, ctrl - 1);

            for (int s = 0; s < subdiv; s++)
            {
                float t = (float)s / subdiv;
                centers[ring] = new Vector2(
                    CatmullRom(KnightSpine[i0].X, KnightSpine[i1].X, KnightSpine[i2].X, KnightSpine[i3].X, t),
                    CatmullRom(KnightSpine[i0].Y, KnightSpine[i1].Y, KnightSpine[i2].Y, KnightSpine[i3].Y, t));
                radii[ring] = new Vector2(
                    CatmullRom(KnightSpine[i0].R, KnightSpine[i1].R, KnightSpine[i2].R, KnightSpine[i3].R, t),
                    CatmullRom(KnightSpine[i0].RZ, KnightSpine[i1].RZ, KnightSpine[i2].RZ, KnightSpine[i3].RZ, t));
                ring++;
            }
        }

        // Final sample at the nose.
        {
            int last = ctrl - 1;
            centers[ring] = new Vector2(KnightSpine[last].X, KnightSpine[last].Y);
            radii[ring] = new Vector2(KnightSpine[last].R, KnightSpine[last].RZ);
        }

        var ringWorld = new Vector3[ringCount, ringSegs];
        var ringUv = new (float U, float V)[ringCount, ringSegs];
        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(wool);

        for (int i = 0; i < ringCount; i++)
        {
            Vector2 prev = centers[Math.Max(i - 1, 0)];
            Vector2 next = centers[Math.Min(i + 1, ringCount - 1)];
            Vector2 tangent = next - prev;
            if (tangent.LengthSquared() < 1e-8f)
                tangent = new Vector2(0f, 1f);
            tangent = Vector2.Normalize(tangent);
            var normal2 = new Vector2(-tangent.Y, tangent.X);

            for (int k = 0; k < ringSegs; k++)
            {
                float ang = (float)k / ringSegs * MathF.Tau;
                float c = MathF.Cos(ang), s = MathF.Sin(ang);
                float cn = MathF.Sign(c) * MathF.Pow(MathF.Abs(c), superExp);
                float sn = MathF.Sign(s) * MathF.Pow(MathF.Abs(s), superExp);

                float lx = centers[i].X + normal2.X * radii[i].X * cn;
                float ly = centers[i].Y + normal2.Y * radii[i].X * cn;
                float lz = radii[i].Y * sn;

                ringWorld[i, k] = new Vector3(cx + lx * mirrorX, baseY + ly, cz + lz);
                ringUv[i, k] = (
                    tu0 + ((float)k / ringSegs) * (tu1 - tu0),
                    tv0 + ((float)i / (ringCount - 1)) * (tv1 - tv0));
            }
        }

        for (int i = 0; i < ringCount - 1; i++)
        {
            for (int k = 0; k < ringSegs; k++)
            {
                int k1 = (k + 1) % ringSegs;
                Vector3 a = ringWorld[i, k];
                Vector3 b = ringWorld[i, k1];
                Vector3 c = ringWorld[i + 1, k1];
                Vector3 d = ringWorld[i + 1, k];

                var ua = ringUv[i, k];
                var ub = ringUv[i, k1];
                var uc = ringUv[i + 1, k1];
                var ud = ringUv[i + 1, k];

                if (mirrorX < 0f)
                {
                    (b, d) = (d, b);
                    (ub, ud) = (ud, ub);
                }

                Vector3 n = SafeNormalize(Vector3.Cross(b - a, c - a));
                AddQuad(verts, a, b, c, d, n, ua, ub, uc, ud);
            }
        }

        // Nose cap: small fan to the last spine point, extended along the tangent for a rounded tip.
        {
            Vector2 prev = centers[ringCount - 2];
            Vector2 next = centers[ringCount - 1];
            Vector2 tangent = Vector2.Normalize(next - prev);
            float lastR = radii[ringCount - 1].X;
            Vector3 capCenter = new(
                cx + (next.X + tangent.X * lastR * 0.45f) * mirrorX,
                baseY + next.Y + tangent.Y * lastR * 0.45f,
                cz);
            Vector3 capOutward = new(tangent.X * mirrorX, tangent.Y, 0f);
            (float U, float V) capUv = ((tu0 + tu1) * 0.5f, (tv0 + tv1) * 0.5f);

            for (int k = 0; k < ringSegs; k++)
            {
                int k1 = (k + 1) % ringSegs;
                Vector3 a = ringWorld[ringCount - 1, k];
                Vector3 b = ringWorld[ringCount - 1, k1];
                Vector3 n = Vector3.Cross(b - a, capCenter - a);
                var ua = ringUv[ringCount - 1, k];
                var ub = ringUv[ringCount - 1, k1];

                if (Vector3.Dot(n, capOutward) < 0f)
                {
                    (a, b) = (b, a);
                    (ua, ub) = (ub, ua);
                    n = -n;
                }

                AddTriangle(verts, a, b, capCenter, SafeNormalize(n), ua, ub, capUv);
            }
        }

        // 3) Mane crest: thin extruded plate along the back of the neck.
        {
            int n = KnightManeProfile.Length;
            var maneWorld = new Vector2[n];
            var maneUv = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 p = KnightManeProfile[i];
                maneWorld[i] = new Vector2(cx + p.X * mirrorX, baseY + p.Y);
                maneUv[i] = new Vector2(Math.Clamp(0.5f + p.X, 0f, 1f), Math.Clamp(p.Y / 1.45f, 0f, 1f));
            }

            AddExtrudedProfile(verts, maneUv, maneWorld, cz - 0.055f, cz + 0.055f, wool);
        }

        // 4) Ears: two tapered spikes on top of the head.
        AddSpike(verts, new Vector3(cx + -0.105f * mirrorX, baseY + 1.225f, cz - 0.078f),
            0.046f, 0.028f, 0.225f, -0.018f * mirrorX, -0.008f, wool);
        AddSpike(verts, new Vector3(cx + -0.105f * mirrorX, baseY + 1.225f, cz + 0.078f),
            0.046f, 0.028f, 0.225f, -0.018f * mirrorX, 0.008f, wool);

        // 5) Eyes: small dark cubes on both sides of the head.
        BlockTexture accent = wool == BlockTexture.WhiteWool ? BlockTexture.BlackWool : BlockTexture.WhiteWool;
        float eyeLocalX = -0.205f * mirrorX;
        float eyeBaseY = baseY + 1.010f - 0.035f;
        AddCube(verts, cx + eyeLocalX, eyeBaseY, cz - 0.170f, 0.07f, 0.07f, 0.06f, accent, accent);
        AddCube(verts, cx + eyeLocalX, eyeBaseY, cz + 0.170f, 0.07f, 0.07f, 0.06f, accent, accent);
    }

    private static float CatmullRom(float p0, float p1, float p2, float p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    /// <summary>Tapered four-sided spike (ear): axis-aligned base quad rising to an offset apex.</summary>
    private static void AddSpike(
        List<float> verts, Vector3 baseCenter,
        float halfX, float halfZ, float height, float tipOffsetX, float tipOffsetZ,
        BlockTexture texture)
    {
        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(texture);
        float uMid = (tu0 + tu1) * 0.5f;
        float uLow = tu0 + 0.15f * (tu1 - tu0);
        float uHigh = tu0 + 0.85f * (tu1 - tu0);
        float vMid = (tv0 + tv1) * 0.5f;

        Vector3 apex = baseCenter + new Vector3(tipOffsetX, height, tipOffsetZ);
        Vector3[] corners =
        {
            baseCenter + new Vector3(-halfX, 0f, -halfZ),
            baseCenter + new Vector3( halfX, 0f, -halfZ),
            baseCenter + new Vector3( halfX, 0f,  halfZ),
            baseCenter + new Vector3(-halfX, 0f,  halfZ),
        };
        (float U, float V)[] cornerUv = { (uLow, tv0), (uHigh, tv0), (uHigh, tv1), (uLow, tv1) };
        Vector3 axisMid = baseCenter + new Vector3(tipOffsetX * 0.4f, height * 0.4f, tipOffsetZ * 0.4f);

        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            Vector3 a = corners[i];
            Vector3 b = corners[j];
            var ua = cornerUv[i];
            var ub = cornerUv[j];
            Vector3 faceCenter = (a + b + apex) / 3f;
            Vector3 n = Vector3.Cross(b - a, apex - a);

            if (Vector3.Dot(n, faceCenter - axisMid) < 0f)
            {
                (a, b) = (b, a);
                (ua, ub) = (ub, ua);
                n = -n;
            }

            AddTriangle(verts, a, b, apex, SafeNormalize(n), ua, ub, (uMid, vMid));
        }
    }

    /// <summary>
    /// Turns a 2D polygon (world X/Y) into a closed 3D prism between zBack and zFront.
    /// Caps are ear-clipped triangles; side walls follow every outline edge (sloped faces welcome).
    /// </summary>
    private static void AddExtrudedProfile(
        List<float> verts,
        IReadOnlyList<Vector2> uvPoints,
        IReadOnlyList<Vector2> world,
        float zBack,
        float zFront,
        BlockTexture texture)
    {
        int n = world.Count;
        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(texture);

        (float U, float V) CapUv(Vector2 normalized) => (
            tu0 + normalized.X * (tu1 - tu0),
            tv0 + normalized.Y * (tv1 - tv0));

        // --- Front (+Z) and back (-Z) caps as ear-clipped triangles ---
        List<int> triangles = TriangulatePolygon(world);
        for (int t = 0; t < triangles.Count; t += 3)
        {
            int a = triangles[t];
            int b = triangles[t + 1];
            int c = triangles[t + 2];

            Vector2 wa = world[a], wb = world[b], wc = world[c];
            (float U, float V) ua = CapUv(uvPoints[a]);
            (float U, float V) ub = CapUv(uvPoints[b]);
            (float U, float V) uc = CapUv(uvPoints[c]);

            AddTriangle(verts,
                new Vector3(wa.X, wa.Y, zFront),
                new Vector3(wb.X, wb.Y, zFront),
                new Vector3(wc.X, wc.Y, zFront),
                Vector3.UnitZ, ua, ub, uc);

            AddTriangle(verts,
                new Vector3(wa.X, wa.Y, zBack),
                new Vector3(wc.X, wc.Y, zBack),
                new Vector3(wb.X, wb.Y, zBack),
                -Vector3.UnitZ, ua, uc, ub);
        }

        // --- Sloped side walls along the outline ---
        bool ccw = SignedArea(world) > 0f;
        for (int k = 0; k < n; k++)
        {
            int iA = ccw ? k : n - 1 - k;
            int iB = ccw ? (k + 1) % n : (n - 2 - k + n) % n;

            Vector2 a = world[iA];
            Vector2 b = world[iB];
            var edge = b - a;
            Vector3 normal = Vector3.Normalize(new Vector3(edge.Y, -edge.X, 0f));

            float vA = tv0 + uvPoints[iA].Y * (tv1 - tv0);
            float vB = tv0 + uvPoints[iB].Y * (tv1 - tv0);

            var aFront = new Vector3(a.X, a.Y, zFront);
            var aBack = new Vector3(a.X, a.Y, zBack);
            var bBack = new Vector3(b.X, b.Y, zBack);
            var bFront = new Vector3(b.X, b.Y, zFront);

            AddQuad(verts, aFront, aBack, bBack, bFront, normal,
                (tu0, vA), (tu1, vA), (tu1, vB), (tu0, vB));
        }
    }

    /// <summary>
    /// Bishop turned profile: (radius, height) from bottom center up the outside to top center.
    /// Rounded plinth, cove and neck, big teardrop mitre, collar and ball finial.
    /// </summary>
    internal static readonly Vector2[] BishopLatheProfile =
    {
        new(0.000f, 0.000f), // bottom center
        new(0.340f, 0.000f),
        new(0.405f, 0.028f), // rounded foot
        new(0.430f, 0.070f),
        new(0.430f, 0.125f),
        new(0.410f, 0.170f),
        new(0.360f, 0.200f),
        new(0.305f, 0.220f), // base top
        new(0.252f, 0.240f), // cove into neck
        new(0.228f, 0.275f),
        new(0.222f, 0.320f), // narrowest neck
        new(0.238f, 0.375f),
        new(0.272f, 0.440f), // mitre swelling
        new(0.318f, 0.520f),
        new(0.352f, 0.610f),
        new(0.368f, 0.700f), // mitre widest
        new(0.368f, 0.780f),
        new(0.352f, 0.860f),
        new(0.322f, 0.935f),
        new(0.282f, 1.000f),
        new(0.238f, 1.055f),
        new(0.194f, 1.100f),
        new(0.150f, 1.138f),
        new(0.112f, 1.170f),
        new(0.082f, 1.198f), // mitre tapering into collar
        new(0.068f, 1.225f), // collar under ball
        new(0.062f, 1.250f), // narrowest neck under ball
        new(0.082f, 1.270f), // ball finial starts
        new(0.108f, 1.296f),
        new(0.125f, 1.330f),
        new(0.132f, 1.370f), // ball widest
        new(0.130f, 1.410f),
        new(0.118f, 1.455f),
        new(0.096f, 1.495f),
        new(0.068f, 1.525f),
        new(0.036f, 1.545f),
        new(0.000f, 1.552f), // top center
    };

    /// <summary>
    /// Fully 3D bishop: lathed base, neck, mitre and ball finial, with the signature diagonal
    /// slash as a dark ribbon hugging the mitre surface on both the +Z and -Z sides.
    /// slashSide = +1 (White) slopes up toward +X seen from +Z; -1 (Black) mirrors it.
    /// </summary>
    private static void AddBishop(List<float> verts, float cx, float baseY, float cz, float slashSide, BlockTexture wool)
    {
        AddLathe(verts, BishopLatheProfile, cx, baseY, cz, 32, 1.552f, wool);

        BlockTexture accent = wool == BlockTexture.WhiteWool ? BlockTexture.BlackWool : BlockTexture.WhiteWool;
        float lean = slashSide >= 0f ? 1f : -1f;
        AddMitreSlash(verts, BishopLatheProfile, cx, baseY, cz, +1f, lean, accent);
        AddMitreSlash(verts, BishopLatheProfile, cx, baseY, cz, -1f, lean, accent);
    }

    /// <summary>Linear radius lookup on a monotonic (radius, height) lathe profile.</summary>
    private static float LatheRadiusAt(Vector2[] profile, float y)
    {
        for (int i = 1; i < profile.Length; i++)
        {
            float y0 = profile[i - 1].Y;
            float y1 = profile[i].Y;
            if (y < y0 || y > y1 || MathF.Abs(y1 - y0) < 1e-6f)
                continue;

            float t = (y - y0) / (y1 - y0);
            return profile[i - 1].X + (profile[i].X - profile[i - 1].X) * t;
        }

        return profile[^1].X;
    }

    /// <summary>
    /// Dark ribbon inlaid along the mitre surface on one side (zSide = +1 for +Z, -1 for -Z).
    /// It runs diagonally from lower-left to upper-right (for lean = +1) in azimuth/height space.
    /// </summary>
    private static void AddMitreSlash(
        List<float> verts, Vector2[] profile,
        float cx, float baseY, float cz,
        float zSide, float lean, BlockTexture texture)
    {
        const float yLow = 0.760f;
        const float yHigh = 1.055f;
        const float halfAngle = 0.31f; // ~18 degrees of azimuth either side of the side center
        const int steps = 12;

        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(texture);
        var centers = new Vector3[steps + 1];
        var normals = new Vector3[steps + 1];

        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            float y = yLow + (yHigh - yLow) * t;
            float r = LatheRadiusAt(profile, y);
            float phi = zSide * MathF.PI * 0.5f + (-zSide * lean) * (t - 0.5f) * 2f * halfAngle;
            float c = MathF.Cos(phi), sn = MathF.Sin(phi);

            centers[i] = new Vector3(cx + (r + 0.014f) * c, baseY + y, cz + (r + 0.014f) * sn);
            normals[i] = new Vector3(c, 0f, sn);
        }

        var left = new Vector3[steps + 1];
        var right = new Vector3[steps + 1];

        for (int i = 0; i <= steps; i++)
        {
            Vector3 tangent = SafeNormalize(centers[Math.Min(i + 1, steps)] - centers[Math.Max(i - 1, 0)]);
            Vector3 binormal = SafeNormalize(Vector3.Cross(normals[i], tangent));
            float t = (float)i / steps;
            float halfWidth = 0.004f + 0.026f * MathF.Pow(MathF.Sin(MathF.PI * t), 0.45f);
            left[i] = centers[i] + binormal * halfWidth;
            right[i] = centers[i] - binormal * halfWidth;
        }

        for (int i = 0; i < steps; i++)
        {
            float v0 = tv0 + ((float)i / steps) * (tv1 - tv0);
            float v1 = tv0 + ((float)(i + 1) / steps) * (tv1 - tv0);

            Vector3 p0 = left[i];
            Vector3 p1 = right[i];
            Vector3 p2 = right[i + 1];
            Vector3 p3 = left[i + 1];
            Vector3 n = SafeNormalize(Vector3.Cross(p1 - p0, p2 - p0));

            AddQuad(verts, p0, p1, p2, p3, n,
                (tu0, v0), (tu1, v0), (tu1, v1), (tu0, v1));
        }
    }

    private static List<int> TriangulatePolygon(IReadOnlyList<Vector2> pts)
    {
        var triangles = new List<int>();
        int n = pts.Count;
        var order = new List<int>(n);

        bool ccw = SignedArea(pts) > 0f;
        if (ccw)
        {
            for (int i = 0; i < n; i++)
                order.Add(i);
        }
        else
        {
            for (int i = n - 1; i >= 0; i--)
                order.Add(i);
        }

        int guard = 0;
        while (order.Count > 3 && guard++ < 4 * n * n)
        {
            bool clipped = false;

            for (int i = 0; i < order.Count; i++)
            {
                int iPrev = order[(i - 1 + order.Count) % order.Count];
                int iCur = order[i];
                int iNext = order[(i + 1) % order.Count];

                Vector2 a = pts[iPrev], b = pts[iCur], c = pts[iNext];
                if (Cross(b - a, c - b) <= 1e-7f)
                    continue; // reflex or collinear corner

                bool contains = false;
                for (int j = 0; j < order.Count; j++)
                {
                    int vi = order[j];
                    if (vi == iPrev || vi == iCur || vi == iNext)
                        continue;

                    if (PointInTriangle(pts[vi], a, b, c))
                    {
                        contains = true;
                        break;
                    }
                }

                if (contains)
                    continue;

                triangles.Add(iPrev);
                triangles.Add(iCur);
                triangles.Add(iNext);
                order.RemoveAt(i);
                clipped = true;
                break;
            }

            if (!clipped)
                break;
        }

        if (order.Count == 3)
        {
            triangles.Add(order[0]);
            triangles.Add(order[1]);
            triangles.Add(order[2]);
        }

        return triangles;
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Cross(b - a, p - a);
        float d2 = Cross(c - b, p - b);
        float d3 = Cross(a - c, p - c);
        return d1 >= -1e-5f && d2 >= -1e-5f && d3 >= -1e-5f;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static float SignedArea(IReadOnlyList<Vector2> pts)
    {
        float area = 0f;
        for (int i = 0; i < pts.Count; i++)
        {
            Vector2 a = pts[i];
            Vector2 b = pts[(i + 1) % pts.Count];
            area += a.X * b.Y - b.X * a.Y;
        }

        return area * 0.5f;
    }

    private static void AddTriangle(
        List<float> verts,
        Vector3 p0, Vector3 p1, Vector3 p2,
        Vector3 normal,
        (float U, float V) uv0, (float U, float V) uv1, (float U, float V) uv2)
    {
        PushVertex(verts, p0, normal, uv0);
        PushVertex(verts, p1, normal, uv1);
        PushVertex(verts, p2, normal, uv2);
    }

    // ------------------------------------------------------------------ highlights

    private void BuildHighlights(World world, Piece? selectedPiece, WorldHit hover, bool hoverValidTarget)
    {
        _highlightDraws.Clear();

        bool selectingMove = selectedPiece is not null && selectedPiece.Kind != PieceKind.Pawn;

        // Hover highlight under the crosshair.
        if (hover.Hit && !(selectedPiece is not null && ReferenceEquals(hover.Piece, selectedPiece)))
        {
            // Moving a knight/bishop/rook/queen: highlight the hovered destination square itself.
            if (selectingMove)
            {
                var tileVerts = new List<float>();
                AddTileHighlightBox(tileVerts, world, hover.X, hover.Z);
                Vector4 tileTint = hoverValidTarget
                    ? new Vector4(0.35f, 1f, 0.50f, 1f)   // legal destination
                    : new Vector4(1f, 0.35f, 0.30f, 1f);  // illegal destination
                _highlightDraws.Add((tileTint, tileVerts));
            }

            if (hover.Piece is { } hoverPiece)
            {
                var verts = new List<float>();
                AddPieceBox(verts, world, hoverPiece);
                Vector4 tint = hoverValidTarget
                    ? new Vector4(0.35f, 1f, 0.50f, 1f)
                    : new Vector4(1f, 1f, 1f, 1f);
                _highlightDraws.Add((tint, verts));
            }
            else if (world.HasMinerals(hover.X, hover.Z))
            {
                var verts = new List<float>();
                AddMineralBox(verts, world, hover.X, hover.Z);
                Vector4 tint = hoverValidTarget
                    ? new Vector4(0.35f, 1f, 0.50f, 1f)
                    : new Vector4(1f, 1f, 1f, 1f);
                _highlightDraws.Add((tint, verts));
            }
        }

        // Persistent thick YELLOW selection box around the selected piece.
        if (selectedPiece is not null)
        {
            var verts = new List<float>();
            AddPieceBox(verts, world, selectedPiece);
            _highlightDraws.Add((new Vector4(1f, 0.86f, 0.25f, 1f), verts));
        }
    }

    /// <summary>Thick square outline sitting on the hovered tile's top surface (destination cursor).</summary>
    private static void AddTileHighlightBox(List<float> verts, World world, int tx, int tz)
    {
        if (!BoardGeometry.InFloor(tx, tz))
            return;

        float y = Rules.MineralHeight(world.MineralsAt(tx, tz)) + 0.02f;
        float cx = tx + 0.5f;
        float cz = tz + 0.5f;
        const float edge = 0.075f;  // outline thickness
        const float bar = 0.05f;    // bar height
        const float inset = 0.015f; // keep just inside the tile
        float span = 1f - 2f * inset;
        float inner = span - 2f * edge;

        AddCube(verts, cx, y, tz + inset + edge * 0.5f, span, bar, edge, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx, y, tz + 1f - inset - edge * 0.5f, span, bar, edge, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, tx + inset + edge * 0.5f, y, cz, edge, bar, inner, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, tx + 1f - inset - edge * 0.5f, y, cz, edge, bar, inner, BlockTexture.Solid, BlockTexture.Solid);
    }

    private static void AddMineralBox(List<float> verts, World world, int tx, int tz)
    {
        if (!BoardGeometry.InFloor(tx, tz))
            return;

        int minerals = world.MineralsAt(tx, tz);
        if (minerals <= 0)
            return;

        AddBoundingBox(verts, tx + 0.5f, 0f, tz + 0.5f, 0.5f, Rules.MineralHeight(minerals), 0.5f);
    }

    private static void AddPieceBox(List<float> verts, World world, Piece piece)
    {
        float baseY = WorldQuery.PieceBaseHeight(world, piece) + piece.RenderYOffset;
        float half = Rules.IsTall(piece.Kind) ? 0.45f : 0.34f;
        AddBoundingBox(verts, piece.RenderX + 0.5f, baseY, piece.RenderZ + 0.5f,
            half, Rules.HeightOf(piece.Kind), half);
    }

    /// <summary>Thick white wireframe box (12 edge bars) around a box volume centered at (cx, cz).</summary>
    private static void AddBoundingBox(List<float> verts, float cx, float baseY, float cz, float halfX, float height, float halfZ)
    {
        const float t = 0.05f; // bar thickness
        const float pad = 0.02f;
        float hx = halfX + pad;
        float hz = halfZ + pad;
        float y0 = baseY - pad;
        float y1 = baseY + height + pad;

        // 4 vertical edges.
        AddCube(verts, cx - hx, y0, cz - hz, t, y1 - y0, t, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx + hx, y0, cz - hz, t, y1 - y0, t, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx - hx, y0, cz + hz, t, y1 - y0, t, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx + hx, y0, cz + hz, t, y1 - y0, t, BlockTexture.Solid, BlockTexture.Solid);

        // 4 edges along X (bottom + top, front + back).
        float spanX = 2f * hx + t;
        AddCube(verts, cx, y0, cz - hz, spanX, t, t, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx, y0, cz + hz, spanX, t, t, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx, y1, cz - hz, spanX, t, t, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx, y1, cz + hz, spanX, t, t, BlockTexture.Solid, BlockTexture.Solid);

        // 4 edges along Z (bottom + top, left + right).
        float spanZ = 2f * hz + t;
        AddCube(verts, cx - hx, y0, cz, t, t, spanZ, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx + hx, y0, cz, t, t, spanZ, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx - hx, y1, cz, t, t, spanZ, BlockTexture.Solid, BlockTexture.Solid);
        AddCube(verts, cx + hx, y1, cz, t, t, spanZ, BlockTexture.Solid, BlockTexture.Solid);
    }

    // ------------------------------------------------------------------ HUD

    // 2D HUD sprites. '#' = shaded solid pixel, 'o' = accent pixel, '.' = empty.
    // Solid pixels are auto-shaded (lit top-left, shadowed bottom-right) like Minecraft item sprites.

    private static readonly string[] GemIcon =
    {
        "....#....",
        "...###...",
        "..#####..",
        ".#######.",
        "#########",
        ".#######.",
        "..#####..",
        "...###...",
        "....#....",
    };

    private static readonly (PieceKind Kind, int Hotkey, int IconIndex)[] HotbarItems =
    {
        (PieceKind.Pawn, 1, 0),
        (PieceKind.Knight, 2, 1),
        (PieceKind.Bishop, 3, 2),
        (PieceKind.Rook, 4, 3),
        (PieceKind.Queen, 5, 4),
    };

    private static readonly Vector4[] GemShadesFull =
    {
        new(0.14f, 0.48f, 0.62f, 1f),
        new(0.42f, 0.92f, 1.00f, 1f),
        new(0.88f, 1.00f, 1.00f, 1f),
        new(0.88f, 1.00f, 1.00f, 1f),
    };

    private static readonly Vector4[] GemShadesEmpty =
    {
        new(0.14f, 0.15f, 0.19f, 0.85f),
        new(0.22f, 0.24f, 0.28f, 0.85f),
        new(0.32f, 0.34f, 0.39f, 0.85f),
        new(0.32f, 0.34f, 0.39f, 0.85f),
    };

    private static readonly Vector4[] ShadowShades =
    {
        new(0.05f, 0.05f, 0.06f, 0.55f),
        new(0.05f, 0.05f, 0.06f, 0.55f),
        new(0.05f, 0.05f, 0.06f, 0.55f),
        new(0.05f, 0.05f, 0.06f, 0.55f),
    };

    private void BuildHud(
        int minerals,
        int selectedSlot,
        Piece? selectedPiece,
        bool mouseCaptured,
        int flashSlot,
        bool flashSuccess,
        float flashAmount,
        float w,
        float h,
        string? banner,
        Vector4 bannerColor,
        string? teamLabel)
    {
        _hudVerts.Clear();
        _hudBatches.Clear();

        int scale = Math.Max(2, (int)(h / 260f)); // 3 at 800p, 4 at 1080p
        int hintScale = Math.Max(2, scale - 1);

        // Crosshair.
        int crossFirst = _hudVerts.Count / FloatsPerVertex;
        float centerX = w * 0.5f;
        float centerY = h * 0.5f;
        float arm = 5f * scale;
        float thick = MathF.Max(2f, MathF.Round(scale * 0.7f));
        AddHudSolidRect(centerX - arm, centerY - thick * 0.5f, centerX + arm, centerY + thick * 0.5f);
        AddHudSolidRect(centerX - thick * 0.5f, centerY - arm, centerX + thick * 0.5f, centerY + arm);
        _hudBatches.Add(new HudBatch(new Vector4(1f, 1f, 1f, 0.95f), crossFirst, _hudVerts.Count / FloatsPerVertex - crossFirst, false));

        // Controls hint, tucked away top-left.
        string hint = mouseCaptured
            ? "WASD MOVE  MOUSE LOOK  CLICK PIECE THEN TARGET  WHEEL/1-5 SELECT  RMB BUY  ESC"
            : "CLICK TO CAPTURE MOUSE  WHEEL/1-5 SELECT  RMB BUY";
        AddHudText(hint, 14f, 12f, hintScale, new Vector4(0.92f, 0.92f, 0.92f, 0.9f), shadow: true);

        if (!string.IsNullOrEmpty(teamLabel))
        {
            float labelW = MeasureText(teamLabel, hintScale);
            AddHudText(teamLabel, w - labelW - 14f, 12f, hintScale, new Vector4(0.82f, 0.94f, 1f, 0.95f), shadow: true);
        }

        // ----- Minecraft-style bottom HUD: minerals row, XP-style bar, 5-slot hotbar -----
        float slotSize = 22f * scale;                       // 66 px at 800p
        float hotbarWidth = slotSize * HotbarItems.Length;  // 5 slots (one per piece)
        float x0 = (w - hotbarWidth) * 0.5f;
        float y0 = h - slotSize - 4f * scale;

        // Experience-style reserve bar (fill = minerals capped at 100).
        float barH = 2.5f * scale;
        float barGap = 1.5f * scale;
        float xpY = y0 - barGap - barH;
        AddHudSolidRect(x0, xpY, x0 + hotbarWidth, xpY + barH, new Vector4(0.05f, 0.05f, 0.06f, 0.88f));
        AddHudSolidRect(x0 + 2f, xpY + 1.5f, x0 + hotbarWidth - 2f, xpY + barH - 1.5f, new Vector4(0.10f, 0.16f, 0.10f, 0.92f));
        float fillFraction = Math.Clamp(minerals / 100f, 0f, 1f);
        float fillWidth = (hotbarWidth - 4f) * fillFraction;
        if (fillWidth > 0f)
        {
            AddHudSolidRect(x0 + 2f, xpY + 1.5f, x0 + 2f + fillWidth, xpY + barH - 1.5f, new Vector4(0.42f, 0.82f, 0.22f, 0.95f));
            AddHudSolidRect(x0 + 2f, xpY + 1.5f, x0 + 2f + fillWidth, xpY + 2.5f, new Vector4(0.72f, 1f, 0.50f, 0.8f));
        }

        // Minerals row: ten gems (each = 10 minerals) left, exact count right.
        float gemPixel = MathF.Max(2f, scale - 1f); // 2 at 800p
        float gemSize = 9f * gemPixel;
        float gemStep = gemSize + 1.2f * scale;
        float rowH = gemSize;
        float rowY = xpY - 2.5f * scale - rowH;
        int fullGems = Math.Clamp(minerals / 10, 0, 10);

        for (int i = 0; i < 10; i++)
        {
            Vector4[] shades = i < fullGems ? GemShadesFull : GemShadesEmpty;
            float gx = x0 + i * gemStep;
            AddHudSprite(GemIcon, gx + gemPixel * 0.5f, rowY + gemPixel * 0.5f, gemPixel, ShadowShades);
            AddHudSprite(GemIcon, gx, rowY, gemPixel, shades);
        }

        string mineralText = $"MINERALS {minerals}";
        float mineralTextWidth = MeasureText(mineralText, hintScale);
        AddHudText(mineralText, x0 + hotbarWidth - mineralTextWidth, rowY + (rowH - 5f * hintScale) * 0.5f, hintScale,
            new Vector4(1f, 1f, 1f, 1f), shadow: true);

        // Hotbar backing + 5 beveled slots (one per piece).
        AddHudSolidRect(x0 - 4f, y0 - 4f, x0 + hotbarWidth + 4f, y0 + slotSize + 4f, new Vector4(0f, 0f, 0f, 0.38f));
        float bevel = MathF.Max(1.5f, scale * 0.6f);

        for (int i = 0; i < HotbarItems.Length; i++)
        {
            float sx = x0 + i * slotSize;
            bool isSelected = i == selectedSlot;

            // Dark edge, translucent fill, light top/left bevel, shadow bottom/right bevel.
            AddHudSolidRect(sx, y0, sx + slotSize, y0 + slotSize, new Vector4(0.06f, 0.06f, 0.08f, 0.88f));
            Vector4 fillTint = isSelected
                ? new Vector4(0.36f, 0.37f, 0.41f, 0.64f)
                : new Vector4(0.27f, 0.28f, 0.31f, 0.55f);
            AddHudSolidRect(sx + 2f, y0 + 2f, sx + slotSize - 2f, y0 + slotSize - 2f, fillTint);
            AddHudSolidRect(sx + 2f, y0 + 2f, sx + slotSize - 2f, y0 + 2f + bevel, new Vector4(0.68f, 0.69f, 0.73f, 0.78f));
            AddHudSolidRect(sx + 2f, y0 + 2f, sx + 2f + bevel, y0 + slotSize - 2f, new Vector4(0.50f, 0.51f, 0.55f, 0.70f));
            AddHudSolidRect(sx + 2f, y0 + slotSize - 2f - bevel, sx + slotSize - 2f, y0 + slotSize - 2f, new Vector4(0.10f, 0.10f, 0.12f, 0.85f));
            AddHudSolidRect(sx + slotSize - 2f - bevel, y0 + 2f, sx + slotSize - 2f, y0 + slotSize - 2f, new Vector4(0.14f, 0.14f, 0.16f, 0.80f));
        }

        // Piece icons, hotkeys and costs.
        float iconSize = slotSize * 0.70f;

        for (int i = 0; i < HotbarItems.Length; i++)
        {
            var (kind, hotkey, iconIndex) = HotbarItems[i];
            int cost = Rules.CostOf(kind);
            bool affordable = minerals >= cost;
            float sx = x0 + i * slotSize;

            float iconX = sx + (slotSize - iconSize) * 0.5f + 1.5f;
            float iconY = y0 + 2.5f;
            float u0 = (iconIndex * HudPieceIcons.IconSize + 1.5f) / HudPieceIcons.AtlasWidth;
            float u1 = ((iconIndex + 1) * HudPieceIcons.IconSize - 1.5f) / HudPieceIcons.AtlasWidth;
            float v0 = 1.5f / HudPieceIcons.AtlasHeight;
            float v1 = (HudPieceIcons.IconSize - 1.5f) / HudPieceIcons.AtlasHeight;
            Vector4 iconTint = affordable
                ? new Vector4(1f, 1f, 1f, 1f)
                : new Vector4(0.55f, 0.55f, 0.58f, 0.90f);

            AddHudIconQuad(iconX + 2f, iconY + 2.5f, iconSize, u0, v0, u1, v1, new Vector4(0.04f, 0.04f, 0.06f, 0.42f));
            AddHudIconQuad(iconX, iconY, iconSize, u0, v0, u1, v1, iconTint);

            AddHudText(hotkey.ToString(), sx + 3f, y0 + 3f, hintScale, new Vector4(0.82f, 0.90f, 1f, 0.95f), shadow: false);

            string costText = cost.ToString();
            float costWidth = MeasureText(costText, hintScale);
            Vector4 costTint = affordable
                ? new Vector4(0.62f, 1f, 0.50f, 1f)
                : new Vector4(1f, 0.42f, 0.38f, 1f);
            AddHudText(costText, sx + (slotSize - costWidth) * 0.5f, y0 + slotSize - 5f * hintScale - 2f, hintScale, costTint, shadow: true);

            if (i == flashSlot && flashAmount > 0f)
            {
                Vector4 flash = flashSuccess
                    ? new Vector4(0.45f, 1f, 0.45f, 0.55f * flashAmount)
                    : new Vector4(1f, 0.3f, 0.25f, 0.55f * flashAmount);
                AddHudSolidRect(sx + 2f, y0 + 2f, sx + slotSize - 2f, y0 + slotSize - 2f, flash);
            }
        }

        // Selector frame last, so it sits on top of the neighbouring slots instead of behind them.
        {
            float sx = x0 + Math.Clamp(selectedSlot, 0, HotbarItems.Length - 1) * slotSize;
            float frame = MathF.Max(2.5f, scale * 0.9f);
            float o = 3f;
            AddHudSolidRect(sx - o, y0 - o, sx + slotSize + o, y0 - o + frame, new Vector4(1f, 1f, 1f, 0.97f));
            AddHudSolidRect(sx - o, y0 + slotSize + o - frame, sx + slotSize + o, y0 + slotSize + o, new Vector4(1f, 1f, 1f, 0.97f));
            AddHudSolidRect(sx - o, y0 - o, sx - o + frame, y0 + slotSize + o, new Vector4(1f, 1f, 1f, 0.97f));
            AddHudSolidRect(sx + slotSize + o - frame, y0 - o, sx + slotSize + o, y0 + slotSize + o, new Vector4(1f, 1f, 1f, 0.97f));
        }

        // Status line above the minerals row: board selection, or what the selected slot will buy.
        string status;
        Vector4 statusTint;
        if (selectedPiece is not null)
        {
            status = selectedPiece.Kind == PieceKind.Pawn
                ? "PAWN SELECTED - CLICK A MINERAL PATCH"
                : $"{selectedPiece.Kind.ToString().ToUpperInvariant()} SELECTED - CLICK A DESTINATION";
            statusTint = new Vector4(1f, 0.90f, 0.42f, 1f);
        }
        else
        {
            int idx = Math.Clamp(selectedSlot, 0, HotbarItems.Length - 1);
            PieceKind kind = HotbarItems[idx].Kind;
            status = $"{kind.ToString().ToUpperInvariant()} - {Rules.CostOf(kind)} MINERALS - RIGHT CLICK TO BUY";
            statusTint = new Vector4(0.88f, 0.95f, 1f, 0.95f);
        }

        float statusWidth = MeasureText(status, hintScale);
        AddHudText(status, (w - statusWidth) * 0.5f, rowY - 5f * hintScale - 8f, hintScale, statusTint, shadow: true);

        // Big centre banner (waiting / countdown / GO / win / lose).
        if (!string.IsNullOrEmpty(banner))
        {
            int bannerScale = scale + 1;
            float bw = MeasureText(banner, bannerScale);
            float by = h * 0.22f;
            AddHudSolidRect(w * 0.5f - bw * 0.5f - 18f, by - 9f, w * 0.5f + bw * 0.5f + 18f, by + 5f * bannerScale + 9f,
                new Vector4(0f, 0f, 0f, 0.48f));
            AddHudText(banner, (w - bw) * 0.5f, by, bannerScale, bannerColor, shadow: true);
        }
    }

    // ------------------------------------------------------------------ menus

    private bool BeginOverlay(IWindow window, out float w, out float h, out float s, out int baseScale, out int small)
    {
        w = h = s = 0f;
        baseScale = small = 0;
        if (_gl is null)
            return false;

        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return false;

        _fbW = size.X;
        _fbH = size.Y;
        w = _fbW;
        h = _fbH;
        s = h / 800f;

        _hudVerts.Clear();
        _hudBatches.Clear();

        baseScale = Math.Max(2, (int)(h / 260f));
        small = Math.Max(2, baseScale - 1);

        // Backdrop + centre panel with accent bars.
        AddHudSolidRect(0, 0, w, h, new Vector4(0.055f, 0.075f, 0.115f, 1f));
        AddHudSolidRect(w * 0.5f - 360f * s, h * 0.06f, w * 0.5f + 360f * s, h * 0.94f, new Vector4(0.085f, 0.11f, 0.165f, 1f));
        AddHudSolidRect(w * 0.5f - 360f * s, h * 0.06f, w * 0.5f + 360f * s, h * 0.06f + 3f * s, new Vector4(0.30f, 0.55f, 0.85f, 0.9f));
        AddHudSolidRect(w * 0.5f - 360f * s, h * 0.94f - 3f * s, w * 0.5f + 360f * s, h * 0.94f, new Vector4(0.30f, 0.55f, 0.85f, 0.9f));
        return true;
    }

    private static string GlString(GL gl, StringName name)
    {
        try
        {
            return gl.GetStringS(name) ?? "<null>";
        }
        catch (Exception ex)
        {
            return $"<error {ex.GetType().Name}: {ex.Message}>";
        }
    }

    /// <summary>Draws the accumulated HUD overlay as a full-screen pass (identity projection, no depth).</summary>
    private double EndOverlay(IWindow window)
    {
        if (_gl is null)
            return 0;

        GL gl = _gl;
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return 0;

        long t0 = Stopwatch.GetTimestamp();
        double Ms(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency;

        gl.ClearColor(0.055f, 0.075f, 0.115f, 1f);
        gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        long tClear = Stopwatch.GetTimestamp();

        gl.Viewport(0, 0, (uint)size.X, (uint)size.Y);
        gl.UseProgram(_program);
        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.CullFace);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.Uniform1(_uEmissive, 1f);
        SetMatrixUniform(gl, _uViewProj, Matrix4x4.Identity);
        long tSetup = Stopwatch.GetTimestamp();

        UploadList(gl, _hudVbo, _hudVerts);
        long tUpload = Stopwatch.GetTimestamp();

        gl.BindVertexArray(_hudVao);
        gl.BindTexture(TextureTarget.Texture2D, _fontTexture);
        int bound = 0; // 0 = font, 1 = icons, 2 = logo
        double drawSumMs = 0;
        double maxBatchMs = 0;
        int maxBatchIndex = -1;
        int batchIndex = 0;
        int textureSwitches = 0;
        foreach (HudBatch batch in _hudBatches)
        {
            long b0 = Stopwatch.GetTimestamp();
            int want = batch.UseLogo ? 2 : (batch.UseIcons ? 1 : 0);
            if (want != bound)
            {
                gl.BindTexture(TextureTarget.Texture2D, want == 2 ? _logoTexture : want == 1 ? _iconTexture : _fontTexture);
                bound = want;
                textureSwitches++;
            }

            gl.Uniform4(_uTint, batch.Tint.X, batch.Tint.Y, batch.Tint.Z, batch.Tint.W);
            gl.DrawArrays(PrimitiveType.Triangles, batch.First, (uint)batch.Count);
            double bms = Ms(b0, Stopwatch.GetTimestamp());
            drawSumMs += bms;
            if (bms > maxBatchMs)
            {
                maxBatchMs = bms;
                maxBatchIndex = batchIndex;
            }

            batchIndex++;
        }

        long tDraws = Stopwatch.GetTimestamp();

        gl.BindVertexArray(0);
        gl.Disable(EnableCap.Blend);
        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.CullFace);
        long tRestore = Stopwatch.GetTimestamp();

        double totalMs = Ms(t0, tRestore);
        if (LogThisFrame || totalMs > 50.0)
        {
            // Note: deliberately no glGetError() here - it forces a pipeline sync and blocks for
            // seconds on a stalled fullscreen frame, which would distort the timings.
            ClientLog.Write($"[render] EndOverlay total={totalMs:0.0}ms clear={Ms(t0, tClear):0.0} setup={Ms(tClear, tSetup):0.0} upload={Ms(tSetup, tUpload):0.0} draws={Ms(tUpload, tDraws):0.0} (sum={drawSumMs:0.0} max={maxBatchMs:0.0}@#{maxBatchIndex} switches={textureSwitches}) restore={Ms(tDraws, tRestore):0.0} batches={_hudBatches.Count} verts={_hudVerts.Count / FloatsPerVertex} fb={size.X}x{size.Y}");
        }

        return totalMs;
    }

    private void DrawOverlayTitle(float w, float y, string title, int titleScale)
    {
        float tw = MeasureText(title, titleScale);
        AddHudText(title, (w - tw) * 0.5f, y, titleScale, new Vector4(0.95f, 0.97f, 1f, 1f), shadow: true);
    }

    private void DrawOverlayStatus(float w, float y, string status, bool statusIsError, int small)
    {
        if (string.IsNullOrEmpty(status))
            return;
        Vector4 color = statusIsError ? new Vector4(1f, 0.45f, 0.40f, 1f) : new Vector4(1f, 0.86f, 0.45f, 1f);
        float sw = MeasureText(status, small);
        AddHudText(status, (w - sw) * 0.5f, y, small, color, shadow: true);
    }

    private void DrawOverlayHints(float w, float h, float s, string hint1, string hint2, int small)
    {
        Vector4 color = new(0.75f, 0.78f, 0.85f, 0.95f);
        float w1 = MeasureText(hint1, small);
        AddHudText(hint1, (w - w1) * 0.5f, h - 72f * s, small, color, shadow: true);
        float w2 = MeasureText(hint2, small);
        AddHudText(hint2, (w - w2) * 0.5f, h - 42f * s, small, color, shadow: true);
    }

    private void DrawBackButton(UiRect rect, bool hovered, float s, int small) =>
        DrawMenuButton(rect, "< BACK", hovered,
            new Vector4(0.20f, 0.22f, 0.30f, 1f), new Vector4(0.30f, 0.34f, 0.46f, 1f), small, s);

    private void DrawSelectionFrame(UiRect r, float s, Vector4 color)
    {
        float o = 4f * s;
        float t = MathF.Max(2f, 3f * s);
        AddHudSolidRect(r.X - o, r.Y - o, r.X + r.W + o, r.Y - o + t, color);
        AddHudSolidRect(r.X - o, r.Y + r.H + o - t, r.X + r.W + o, r.Y + r.H + o, color);
        AddHudSolidRect(r.X - o, r.Y - o, r.X - o + t, r.Y + r.H + o, color);
        AddHudSolidRect(r.X + r.W + o - t, r.Y - o, r.X + r.W + o, r.Y + r.H + o, color);
    }

    /// <summary>Draws the procedural stone-block logo texture (rows stored top-to-bottom).</summary>
    private void AddHudLogoQuad(float x, float y, float w, float h)
    {
        int first = _hudVerts.Count / FloatsPerVertex;
        AddHudQuad(x, y, x + w, y + h, 0f, 1f, 1f, 0f);
        int count = _hudVerts.Count / FloatsPerVertex - first;
        if (count > 0)
            _hudBatches.Add(new HudBatch(Vector4.One, first, count, false, true));
    }

    public void RenderMainMenu(IWindow window, int hoverButton, int selectedButton, string status, bool statusIsError)
    {
        long tStart = Stopwatch.GetTimestamp();
        if (!BeginOverlay(window, out float w, out float h, out float s, out int baseScale, out int small))
            return;
        long tAfterBegin = Stopwatch.GetTimestamp();

        // Stone-block logo, centred and snapped to whole pixels.
        float logoW = MathF.Round(560f * s);
        float logoH = MathF.Round(logoW * GameLogo.Height / GameLogo.Width);
        float logoX = MathF.Round((w - logoW) * 0.5f);
        float logoY = MathF.Round(h * 0.12f);
        AddHudLogoQuad(logoX, logoY, logoW, logoH);

        var layout = MenuLayout.MainMenu(w, h);
        bool hl0 = hoverButton == 0 || (hoverButton < 0 && selectedButton == 0);
        bool hl1 = hoverButton == 1 || (hoverButton < 0 && selectedButton == 1);
        bool hl2 = hoverButton == 2 || (hoverButton < 0 && selectedButton == 2);

        DrawMenuButton(layout.Multiplayer, "MULTIPLAYER", hl0,
            new Vector4(0.16f, 0.36f, 0.62f, 1f), new Vector4(0.24f, 0.50f, 0.82f, 1f), baseScale, s);
        DrawMenuButton(layout.SinglePlayer, "SINGLE PLAYER", hl1,
            new Vector4(0.44f, 0.24f, 0.56f, 1f), new Vector4(0.60f, 0.36f, 0.78f, 1f), baseScale, s);
        DrawMenuButton(layout.Settings, "SETTINGS", hl2,
            new Vector4(0.20f, 0.42f, 0.38f, 1f), new Vector4(0.28f, 0.58f, 0.52f, 1f), baseScale, s);

        DrawOverlayStatus(w, h * 0.68f, status, statusIsError, small);
        DrawOverlayHints(w, h, s, "CLICK A BUTTON  OR UP/DOWN + ENTER", "F11 FULLSCREEN   ESC QUIT", small);
        long tBeforeEnd = Stopwatch.GetTimestamp();
        double endMs = EndOverlay(window);
        if (LogThisFrame || endMs > 50.0)
        {
            double beginMs = (tAfterBegin - tStart) * 1000.0 / Stopwatch.Frequency;
            double buildMs = (tBeforeEnd - tAfterBegin) * 1000.0 / Stopwatch.Frequency;
            ClientLog.Write($"[render] MainMenu beginOverlay={beginMs:0.00}ms cpuBuild={buildMs:0.00}ms endOverlayCall={endMs:0.0}ms batches={_hudBatches.Count} verts={_hudVerts.Count / FloatsPerVertex} fb={_fbW}x{_fbH}");
        }
    }

    public void RenderMultiplayerMenu(IWindow window, string ip, string port, int focusedField, int hoverButton, string status, bool statusIsError)
    {
        if (!BeginOverlay(window, out float w, out float h, out float s, out int baseScale, out int small))
            return;

        DrawOverlayTitle(w, h * 0.115f, "MULTIPLAYER", baseScale * 2);
        var layout = MenuLayout.Multiplayer(w, h);
        DrawBackButton(layout.Back, hoverButton == 0, s, small);

        Vector4 labelColor = new(0.72f, 0.82f, 0.95f, 1f);
        AddHudText("IP", layout.IpField.X + 4f, layout.IpField.Y - 5f * baseScale - 8f * s, baseScale, labelColor, shadow: false);
        AddHudText("PORT", layout.PortField.X + 4f, layout.PortField.Y - 5f * baseScale - 8f * s, baseScale, labelColor, shadow: false);
        DrawMenuField(layout.IpField, ip, focusedField == 0, baseScale, s);
        DrawMenuField(layout.PortField, port, focusedField == 1, baseScale, s);

        DrawMenuButton(layout.HostButton, "HOST", hoverButton == 1,
            new Vector4(0.16f, 0.36f, 0.62f, 1f), new Vector4(0.24f, 0.50f, 0.82f, 1f), baseScale, s);
        DrawMenuButton(layout.JoinButton, "JOIN", hoverButton == 2,
            new Vector4(0.15f, 0.48f, 0.30f, 1f), new Vector4(0.23f, 0.66f, 0.42f, 1f), baseScale, s);

        DrawOverlayStatus(w, h * 0.72f, status, statusIsError, small);
        DrawOverlayHints(w, h, s,
            "TYPE TO EDIT THE FOCUSED FIELD  TAB SWITCH FIELD  BACKSPACE DELETE",
            "CLICK A BUTTON  ENTER JOIN  F1 HOST  ESC BACK  F11 FULLSCREEN", small);
        EndOverlay(window);
    }

    public void RenderSinglePlayerMenu(IWindow window, int selectedLevel, int hoverLevel, int hoverButton, string status, bool statusIsError)
    {
        if (!BeginOverlay(window, out float w, out float h, out float s, out int baseScale, out int small))
            return;

        DrawOverlayTitle(w, h * 0.115f, "SINGLE PLAYER", baseScale * 2);
        var layout = MenuLayout.SinglePlayer(w, h);
        DrawBackButton(layout.Back, hoverButton == 0, s, small);

        AddHudText("LEVEL", layout.Levels[0].X + 4f, layout.Levels[0].Y - 5f * baseScale - 14f * s, baseScale,
            new Vector4(0.72f, 0.82f, 0.95f, 1f), shadow: false);

        string[] names = { "EASY", "MEDIUM", "HARD" };
        for (int i = 0; i < 3; i++)
        {
            bool selected = selectedLevel == i;
            bool hovered = hoverLevel == i;
            DrawMenuButton(layout.Levels[i], names[i], selected || hovered,
                new Vector4(0.20f, 0.22f, 0.34f, 1f), new Vector4(0.44f, 0.26f, 0.62f, 1f), baseScale, s);
            if (selected)
                DrawSelectionFrame(layout.Levels[i], s, new Vector4(1f, 0.86f, 0.25f, 1f));
        }

        string info = "YOU: WHITE      CPU: BLACK";
        float iw = MeasureText(info, baseScale);
        AddHudText(info, (w - iw) * 0.5f, h * 0.54f, baseScale, new Vector4(0.82f, 0.88f, 0.96f, 1f), shadow: true);

        DrawMenuButton(layout.Start, "START", hoverButton == 1,
            new Vector4(0.15f, 0.48f, 0.30f, 1f), new Vector4(0.23f, 0.66f, 0.42f, 1f), baseScale, s);

        DrawOverlayStatus(w, h * 0.77f, status, statusIsError, small);
        DrawOverlayHints(w, h, s,
            "LEFT/RIGHT OR CLICK LEVEL  ENTER START  ESC BACK",
            "F11 FULLSCREEN", small);
        EndOverlay(window);
    }

    public void RenderSettingsMenu(
        IWindow window,
        bool fullscreen,
        bool vsync,
        int windowW,
        int windowH,
        double sensitivity,
        double fovDegrees,
        int selectedRow,
        int hoverRow,
        int hoverButton,
        string status,
        bool statusIsError)
    {
        if (!BeginOverlay(window, out float w, out float h, out float s, out int baseScale, out int small))
            return;

        DrawOverlayTitle(w, h * 0.115f, "SETTINGS", baseScale * 2);
        var layout = MenuLayout.Settings(w, h);
        DrawBackButton(layout.Back, hoverButton == 0, s, small);

        Vector4 accent = new(0.55f, 0.80f, 1f, 1f);
        AddHudText("DISPLAY", layout.Rows[0].X + 4f * s, layout.Header1Y, baseScale, accent, shadow: false);
        AddHudText("CONTROLS", layout.Rows[0].X + 4f * s, layout.Header2Y, baseScale, accent, shadow: false);

        string[] labels = { "FULLSCREEN (F11)", "VSYNC", "WINDOW SIZE", "MOUSE SENSITIVITY", "FIELD OF VIEW" };
        string[] values =
        {
            fullscreen ? "[ ON ]" : "[ OFF ]",
            vsync ? "[ ON ]" : "[ OFF ]",
            $"< {windowW}X{windowH} >",
            $"< {sensitivity.ToString("0.00", CultureInfo.InvariantCulture)}X >",
            $"< {fovDegrees.ToString("0", CultureInfo.InvariantCulture)} DEG >",
        };

        Vector4 labelColor = new(0.84f, 0.90f, 0.98f, 1f);
        Vector4 valueColor = new(1f, 0.88f, 0.45f, 1f);
        Vector4 onColor = new(0.55f, 1f, 0.60f, 1f);
        Vector4 offColor = new(0.80f, 0.55f, 0.52f, 1f);
        float labelX = layout.Rows[0].X + 26f * s;
        float valueRight = layout.Rows[0].X + layout.Rows[0].W - 14f * s;

        for (int i = 0; i < layout.Rows.Length; i++)
        {
            UiRect r = layout.Rows[i];
            bool selected = selectedRow == i;
            bool hovered = hoverRow == i;
            if (selected || hovered)
            {
                AddHudSolidRect(r.X, r.Y, r.X + r.W, r.Y + r.H,
                    selected ? new Vector4(0.17f, 0.22f, 0.34f, 0.95f) : new Vector4(0.12f, 0.15f, 0.23f, 0.90f));
            }

            if (selected)
                AddHudSolidRect(r.X, r.Y, r.X + 4f * s, r.Y + r.H, new Vector4(1f, 0.86f, 0.25f, 1f));

            float ty = r.Y + (r.H - 5f * baseScale) * 0.5f;
            if (selected)
                AddHudText(">", r.X + 8f * s, ty, baseScale, new Vector4(1f, 0.86f, 0.25f, 1f), shadow: false);
            AddHudText(labels[i], labelX, ty, baseScale, labelColor, shadow: false);

            float vw = MeasureText(values[i], baseScale);
            bool isOn = i == 0 ? fullscreen : vsync;
            Vector4 vc = i <= 1 ? (isOn ? onColor : offColor) : valueColor;
            AddHudText(values[i], valueRight - vw, ty, baseScale, vc, shadow: false);
        }

        DrawMenuButton(layout.BackToMenu, "BACK TO MENU", hoverButton == 1,
            new Vector4(0.20f, 0.22f, 0.30f, 1f), new Vector4(0.30f, 0.34f, 0.46f, 1f), baseScale, s);

        DrawOverlayStatus(w, h * 0.77f, status, statusIsError, small);
        DrawOverlayHints(w, h, s,
            "UP/DOWN SELECT  LEFT/RIGHT CHANGE  ENTER TOGGLE  ESC BACK",
            "F11 TOGGLE FULLSCREEN (WORKS IN GAME TOO)", small);
        EndOverlay(window);
    }

    // ------------------------------------------------------------------ post-match stats screen

    public void RenderStats(IWindow window, Team myTeam, Team winner, double matchSeconds, IReadOnlyList<TeamStats>? stats, bool hoverBack)
    {
        if (_gl is null)
            return;

        GL gl = _gl;
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return;

        _fbW = size.X;
        _fbH = size.Y;
        float w = _fbW;
        float h = _fbH;
        float s = h / 800f;

        _hudVerts.Clear();
        _hudBatches.Clear();

        int baseScale = Math.Max(2, (int)(h / 260f));
        int small = Math.Max(2, baseScale - 1);

        // Backdrop + panel.
        AddHudSolidRect(0, 0, w, h, new Vector4(0.055f, 0.075f, 0.115f, 1f));
        float panelHalf = 470f * s;
        AddHudSolidRect(w * 0.5f - panelHalf, h * 0.05f, w * 0.5f + panelHalf, h * 0.95f, new Vector4(0.085f, 0.11f, 0.165f, 1f));
        Vector4 accent = winner == myTeam ? new Vector4(0.35f, 0.85f, 0.45f, 0.95f) : new Vector4(0.85f, 0.35f, 0.32f, 0.95f);
        AddHudSolidRect(w * 0.5f - panelHalf, h * 0.05f, w * 0.5f + panelHalf, h * 0.05f + 3f * s, accent);
        AddHudSolidRect(w * 0.5f - panelHalf, h * 0.95f - 3f * s, w * 0.5f + panelHalf, h * 0.95f, accent);

        // Title + personal result.
        string title = winner == Team.White ? "WHITE WINS" : "BLACK WINS";
        int titleScale = baseScale * 2;
        float titleW = MeasureText(title, titleScale);
        AddHudText(title, (w - titleW) * 0.5f, h * 0.085f, titleScale, new Vector4(0.98f, 0.92f, 0.45f, 1f), shadow: true);

        string result = winner == myTeam ? "YOU WIN!" : "YOU LOSE!";
        float resultW = MeasureText(result, baseScale);
        Vector4 resultColor = winner == myTeam ? new Vector4(0.50f, 1f, 0.55f, 1f) : new Vector4(1f, 0.45f, 0.40f, 1f);
        AddHudText(result, (w - resultW) * 0.5f, h * 0.085f + 5f * titleScale + 16f * s, baseScale, resultColor, shadow: true);

        // Duration.
        int totalSeconds = (int)Math.Max(0, Math.Round(matchSeconds));
        string duration = $"MATCH TIME  {totalSeconds / 60}:{totalSeconds % 60:00}";
        float durationW = MeasureText(duration, small);
        AddHudText(duration, (w - durationW) * 0.5f, h * 0.26f, small, new Vector4(0.82f, 0.88f, 0.96f, 1f), shadow: true);

        // Stats table.
        TeamStats wStats = FindStats(stats, Team.White);
        TeamStats bStats = FindStats(stats, Team.Black);

        int tableScale = baseScale;
        float labelX = w * 0.5f - 400f * s;
        float whiteX = w * 0.5f - 30f * s;
        float blackX = w * 0.5f + 210f * s;
        float headerY = h * 0.34f;

        AddHudText("STAT", labelX, headerY, tableScale, new Vector4(0.65f, 0.75f, 0.9f, 1f), shadow: true);
        DrawCenteredText("WHITE", whiteX, headerY, tableScale, new Vector4(0.95f, 0.95f, 1f, 1f));
        DrawCenteredText("BLACK", blackX, headerY, tableScale, new Vector4(0.82f, 0.86f, 0.95f, 1f));
        AddHudSolidRect(labelX, headerY + 5f * tableScale + 6f * s, blackX + 110f * s, headerY + 5f * tableScale + 8f * s,
            new Vector4(0.35f, 0.45f, 0.6f, 0.7f));

        (string Label, int White, int Black)[] rows =
        {
            ("MINERALS MINED", wStats.Mined, bStats.Mined),
            ("MINERALS NOW", wStats.Minerals, bStats.Minerals),
            ("PIECES BOUGHT", wStats.Bought, bStats.Bought),
            ("PIECES LOST", wStats.Lost, bStats.Lost),
            ("PIECES LEFT", wStats.Remaining, bStats.Remaining),
        };

        float rowY = headerY + 5f * tableScale + 22f * s;
        float rowStep = 5f * tableScale + 20f * s;
        for (int i = 0; i < rows.Length; i++)
        {
            if (i % 2 == 0)
            {
                AddHudSolidRect(labelX - 12f * s, rowY - 5f * s, blackX + 120f * s, rowY + 5f * tableScale + 5f * s,
                    new Vector4(0.12f, 0.15f, 0.21f, 0.55f));
            }

            AddHudText(rows[i].Label, labelX, rowY, tableScale, new Vector4(0.84f, 0.88f, 0.95f, 1f), shadow: true);
            DrawCenteredText(rows[i].White.ToString(), whiteX, rowY, tableScale,
                myTeam == Team.White ? new Vector4(1f, 0.95f, 0.70f, 1f) : new Vector4(0.88f, 0.90f, 0.95f, 1f));
            DrawCenteredText(rows[i].Black.ToString(), blackX, rowY, tableScale,
                myTeam == Team.Black ? new Vector4(1f, 0.95f, 0.70f, 1f) : new Vector4(0.80f, 0.84f, 0.92f, 1f));
            rowY += rowStep;
        }

        // Back button + hint.
        UiRect backRect = MenuLayout.StatsBackButton(w, h);
        DrawMenuButton(backRect, "BACK TO MENU", hoverBack,
            new Vector4(0.16f, 0.36f, 0.62f, 1f), new Vector4(0.24f, 0.50f, 0.82f, 1f), baseScale, s);
        string hint = "CLICK BACK TO MENU OR PRESS ENTER";
        float hintW = MeasureText(hint, small);
        AddHudText(hint, (w - hintW) * 0.5f, h - 44f * s, small, new Vector4(0.75f, 0.78f, 0.85f, 0.95f), shadow: true);

        // Draw overlay with the HUD pipeline.
        gl.ClearColor(0.055f, 0.075f, 0.115f, 1f);
        gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        gl.Viewport(0, 0, (uint)size.X, (uint)size.Y);
        gl.UseProgram(_program);
        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.CullFace);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.Uniform1(_uEmissive, 1f);
        SetMatrixUniform(gl, _uViewProj, Matrix4x4.Identity);

        UploadList(gl, _hudVbo, _hudVerts);
        gl.BindVertexArray(_hudVao);
        gl.BindTexture(TextureTarget.Texture2D, _fontTexture);
        foreach (HudBatch batch in _hudBatches)
        {
            gl.Uniform4(_uTint, batch.Tint.X, batch.Tint.Y, batch.Tint.Z, batch.Tint.W);
            gl.DrawArrays(PrimitiveType.Triangles, batch.First, (uint)batch.Count);
        }

        gl.BindVertexArray(0);
        gl.Disable(EnableCap.Blend);
        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.CullFace);
    }

    private static TeamStats FindStats(IReadOnlyList<TeamStats>? stats, Team team)
    {
        if (stats is not null)
        {
            foreach (TeamStats s in stats)
            {
                if (s.Team == team)
                    return s;
            }
        }

        return new TeamStats { Team = team };
    }

    private void DrawCenteredText(string text, float centerX, float y, int textScale, Vector4 tint)
    {
        float width = MeasureText(text, textScale);
        AddHudText(text, centerX - width * 0.5f, y, textScale, tint, shadow: true);
    }

    private void DrawMenuField(UiRect rect, string value, bool focused, int textScale, float s)
    {
        float border = MathF.Max(2f, 3f * s * (focused ? 1.3f : 0.8f));
        Vector4 borderColor = focused ? new Vector4(1f, 0.86f, 0.25f, 1f) : new Vector4(0.42f, 0.46f, 0.56f, 1f);
        AddHudSolidRect(rect.X, rect.Y, rect.X + rect.W, rect.Y + rect.H, borderColor);
        AddHudSolidRect(rect.X + border, rect.Y + border, rect.X + rect.W - border, rect.Y + rect.H - border,
            new Vector4(0.055f, 0.07f, 0.11f, 1f));
        float textY = rect.Y + (rect.H - 5f * textScale) * 0.5f;
        AddHudText(value, rect.X + 12f * s, textY, textScale, new Vector4(0.95f, 0.97f, 1f, 1f), shadow: false);
    }

    private void DrawMenuButton(UiRect rect, string label, bool hovered, Vector4 normal, Vector4 hover, int textScale, float s)
    {
        AddHudSolidRect(rect.X - 3f, rect.Y - 3f, rect.X + rect.W + 3f, rect.Y + rect.H + 3f, new Vector4(0.03f, 0.04f, 0.06f, 0.95f));
        AddHudSolidRect(rect.X, rect.Y, rect.X + rect.W, rect.Y + rect.H, hovered ? hover : normal);
        float hi = MathF.Max(2f, 3f * s);
        AddHudSolidRect(rect.X, rect.Y, rect.X + rect.W, rect.Y + hi, new Vector4(1f, 1f, 1f, 0.28f));
        AddHudSolidRect(rect.X, rect.Y + rect.H - hi, rect.X + rect.W, rect.Y + rect.H, new Vector4(0f, 0f, 0f, 0.35f));
        float tw = MeasureText(label, textScale);
        float ty = rect.Y + (rect.H - 5f * textScale) * 0.5f;
        AddHudText(label, rect.X + (rect.W - tw) * 0.5f, ty, textScale, new Vector4(1f, 1f, 1f, 1f), shadow: true);
    }

    private static float MeasureText(string text, float scale) => text.Length * 4f * scale - scale;

    private void AddHudText(string text, float x, float y, float scale, Vector4 tint, bool shadow)
    {
        // Snap text to whole framebuffer pixels so glyph quads never straddle pixel edges.
        x = MathF.Round(x);
        y = MathF.Round(y);
        if (shadow)
            AddHudTextRun(text, x + scale, y + scale, scale, new Vector4(0.06f, 0.06f, 0.06f, 0.85f));

        AddHudTextRun(text, x, y, scale, tint);
    }

    private void AddHudTextRun(string text, float x, float y, float scale, Vector4 tint)
    {
        int first = _hudVerts.Count / FloatsPerVertex;
        float cursor = x;

        foreach (char raw in text)
        {
            char c = char.ToUpperInvariant(raw);
            if (c != ' ' && PixelFont.GlyphUv(c) is { } uv)
            {
                AddHudQuad(cursor, y, cursor + 3f * scale, y + 5f * scale, uv.U0, uv.V0, uv.U1, uv.V1);
            }

            cursor += 4f * scale;
        }

        int count = _hudVerts.Count / FloatsPerVertex - first;
        if (count > 0)
            _hudBatches.Add(new HudBatch(tint, first, count, false));
    }

    private void AddHudSolidRect(float x0, float y0, float x1, float y1)
    {
        var (u0, v0, u1, v1) = PixelFont.WhiteUv();
        AddHudQuad(x0, y0, x1, y1, u0, v0, u1, v1);
    }

    /// <summary>Solid rect added as its own tinted draw batch.</summary>
    private void AddHudSolidRect(float x0, float y0, float x1, float y1, Vector4 tint)
    {
        int first = _hudVerts.Count / FloatsPerVertex;
        AddHudSolidRect(x0, y0, x1, y1);
        int count = _hudVerts.Count / FloatsPerVertex - first;
        if (count > 0)
            _hudBatches.Add(new HudBatch(tint, first, count, false));
    }

    /// <summary>Textured quad sampled from the smooth HUD piece icon atlas (drawn with linear filtering).</summary>
    private void AddHudIconQuad(float x, float y, float size, float u0, float v0, float u1, float v1, Vector4 tint)
    {
        int first = _hudVerts.Count / FloatsPerVertex;
        AddHudQuad(x, y, x + size, y + size, u0, v0, u1, v1);
        int count = _hudVerts.Count / FloatsPerVertex - first;
        if (count > 0)
            _hudBatches.Add(new HudBatch(tint, first, count, true));
    }

    /// <summary>
    /// Draws a pixel-art sprite with automatic top-left lighting: '#' pixels become bright/mid/dark
    /// depending on which neighbours they touch; 'o' pixels use the accent shade.
    /// shades[0] = dark, [1] = mid, [2] = bright, [3] = accent.
    /// </summary>
    private void AddHudSprite(string[] pattern, float x, float y, float pixel, Vector4[] shades)
    {
        bool Filled(int c, int r) =>
            r >= 0 && r < pattern.Length && c >= 0 && c < pattern[r].Length && pattern[r][c] != '.';

        for (int pass = 0; pass < 4; pass++)
        {
            int first = _hudVerts.Count / FloatsPerVertex;
            var (u0, v0, u1, v1) = PixelFont.WhiteUv();

            for (int row = 0; row < pattern.Length; row++)
            {
                string line = pattern[row];
                for (int col = 0; col < line.Length; col++)
                {
                    char ch = line[col];
                    if (ch == '.')
                        continue;

                    if (pass == 3)
                    {
                        if (ch != 'o')
                            continue;
                    }
                    else
                    {
                        if (ch != '#')
                            continue;

                        bool up = Filled(col, row - 1);
                        bool left = Filled(col - 1, row);
                        bool down = Filled(col, row + 1);
                        bool right = Filled(col + 1, row);

                        int shade;
                        if (!up || !left)
                            shade = 2;      // bright rim (lit from top-left)
                        else if (!down || !right)
                            shade = 0;      // dark rim (bottom-right)
                        else
                            shade = 1;      // mid body

                        if (shade != pass)
                            continue;
                    }

                    float px0 = x + col * pixel;
                    float py0 = y + row * pixel;
                    AddHudQuad(px0, py0, px0 + pixel, py0 + pixel, u0, v0, u1, v1);
                }
            }

            int count = _hudVerts.Count / FloatsPerVertex - first;
            if (count > 0)
                _hudBatches.Add(new HudBatch(shades[pass], first, count, false));
        }
    }

    private void AddHudQuad(float px0, float py0, float px1, float py1, float u0, float v0, float u1, float v1)
    {
        float nx0 = 2f * px0 / _fbW - 1f;
        float nx1 = 2f * px1 / _fbW - 1f;
        float ny0 = 1f - 2f * py0 / _fbH;
        float ny1 = 1f - 2f * py1 / _fbH;

        var tl = new Vector3(nx0, ny0, 0f);
        var tr = new Vector3(nx1, ny0, 0f);
        var br = new Vector3(nx1, ny1, 0f);
        var bl = new Vector3(nx0, ny1, 0f);

        AddQuad(_hudVerts, tl, tr, br, bl, new Vector3(0f, 0f, 1f),
            (u0, v1), (u1, v1), (u1, v0), (u0, v0));
    }

    // ------------------------------------------------------------------ GL helpers

    private sealed class BufferUploadState
    {
        public nuint CapacityBytes;
        public float[]? LastData;
        public int LastCount;
        public long UploadCount;
        public long SkipCount;
        public long ReallocCount;
    }

    private readonly Dictionary<uint, BufferUploadState> _bufferStates = new();

    /// <summary>
    /// Uploads vertex data to a VBO without reallocating its storage every frame. The storage is
    /// allocated once (and only grown when needed) and updated in place with glBufferSubData;
    /// identical consecutive contents are skipped entirely. Reallocating via glBufferData every
    /// frame was measured to block for 2-4 seconds per frame at fullscreen on some drivers.
    /// </summary>
    private void UploadList(GL gl, uint vbo, List<float> data)
    {
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        if (data.Count == 0)
            return;

        if (!_bufferStates.TryGetValue(vbo, out BufferUploadState? state))
        {
            state = new BufferUploadState();
            _bufferStates[vbo] = state;
        }

        ReadOnlySpan<float> span = CollectionsMarshal.AsSpan(data);
        if (state.LastData is not null && state.LastCount == data.Count && span.SequenceEqual(state.LastData.AsSpan(0, state.LastCount)))
        {
            state.SkipCount++;
            return;
        }

        nuint bytes = (nuint)(data.Count * sizeof(float));
        if (bytes > state.CapacityBytes)
        {
            nuint newCapacity = Math.Max(bytes, state.CapacityBytes == 0 ? (nuint)4096 : state.CapacityBytes * 2);
            gl.BufferData<float>(BufferTargetARB.ArrayBuffer, newCapacity, (ReadOnlySpan<float>)ReadOnlySpan<float>.Empty, BufferUsageARB.DynamicDraw);
            state.CapacityBytes = newCapacity;
            state.ReallocCount++;
        }

        gl.BufferSubData<float>(BufferTargetARB.ArrayBuffer, 0, span);

        if (state.LastData is null || state.LastData.Length < data.Count)
            state.LastData = new float[data.Count];
        span.CopyTo(state.LastData);
        state.LastCount = data.Count;
        state.UploadCount++;
    }

    private static unsafe void SetMatrixUniform(GL gl, int location, Matrix4x4 matrix)
    {
        // System.Numerics uses row-vector math; passing its row-major memory as-is makes
        // OpenGL interpret it as the transpose, which is exactly what GLSL wants.
        gl.UniformMatrix4(location, 1, false, (float*)&matrix);
    }

    private void CreateShadowResources(GL gl)
    {
        _shadowTexture = gl.GenTexture();
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _shadowTexture);
        unsafe
        {
            gl.TexImage2D(
                TextureTarget.Texture2D,
                0,
                InternalFormat.DepthComponent24,
                ShadowMapSize,
                ShadowMapSize,
                0,
                PixelFormat.DepthComponent,
                PixelType.Float,
                (void*)0);
        }

        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        _shadowFbo = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        gl.FramebufferTexture2D(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.DepthAttachment,
            TextureTarget.Texture2D,
            _shadowTexture,
            0);
        gl.DrawBuffer(DrawBufferMode.None);
        gl.ReadBuffer(ReadBufferMode.None);

        var status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != (GLEnum)FramebufferStatus.Complete)
            throw new InvalidOperationException($"Shadow framebuffer incomplete: {status}");

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private static void CreateParticleVertexArray(GL gl, out uint vao, out uint vbo)
    {
        vao = gl.GenVertexArray();
        gl.BindVertexArray(vao);
        vbo = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);

        const int stride = 7 * sizeof(float); // pos(3) + rgba(4)
        unsafe
        {
            gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
            gl.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
        }

        gl.EnableVertexAttribArray(0);
        gl.EnableVertexAttribArray(1);
        gl.BindVertexArray(0);
    }

    /// <summary>Draws camera-facing colored particle quads with alpha blending, no depth write.</summary>
    private void RenderParticles(GL gl, IReadOnlyList<Particle> particles, Matrix4x4 viewProjection, Vector3 forward)
    {
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        Vector3 up = Vector3.Cross(right, forward);

        _particleVerts.Clear();
        const int floatsPerVertex = 7;

        foreach (Particle p in particles)
        {
            float t = Math.Clamp(p.Life / p.MaxLife, 0f, 1f);
            Vector4 color = Vector4.Lerp(p.ColorEnd, p.ColorStart, t);
            float size = p.Size * (0.35f + 0.65f * MathF.Sqrt(t));

            Vector3 r = right * size;
            Vector3 u = up * size;
            Vector3 bl = p.Position - r - u;
            Vector3 br = p.Position + r - u;
            Vector3 tr = p.Position + r + u;
            Vector3 tl = p.Position - r + u;

            PushParticleVertex(bl, color);
            PushParticleVertex(br, color);
            PushParticleVertex(tr, color);
            PushParticleVertex(bl, color);
            PushParticleVertex(tr, color);
            PushParticleVertex(tl, color);

            // Bright white core for a punchier, more obvious spark.
            float core = size * 0.45f;
            Vector4 coreColor = new(1f, 1f, 1f, color.W * 0.85f);
            Vector3 cr = right * core;
            Vector3 cu = up * core;
            Vector3 cbl = p.Position - cr - cu;
            Vector3 cbr = p.Position + cr - cu;
            Vector3 ctr = p.Position + cr + cu;
            Vector3 ctl = p.Position - cr + cu;

            PushParticleVertex(cbl, coreColor);
            PushParticleVertex(cbr, coreColor);
            PushParticleVertex(ctr, coreColor);
            PushParticleVertex(cbl, coreColor);
            PushParticleVertex(ctr, coreColor);
            PushParticleVertex(ctl, coreColor);
        }

        if (_particleVerts.Count == 0)
            return;

        UploadList(gl, _particleVbo, _particleVerts);

        gl.UseProgram(_particleProgram);
        SetMatrixUniform(gl, _uParticleViewProj, viewProjection);
        gl.BindVertexArray(_particleVao);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        gl.Disable(EnableCap.CullFace);
        gl.DepthMask(false);
        gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)(_particleVerts.Count / floatsPerVertex));
        gl.DepthMask(true);
        gl.Enable(EnableCap.CullFace);
    }

    private void PushParticleVertex(Vector3 position, Vector4 color)
    {
        _particleVerts.Add(position.X);
        _particleVerts.Add(position.Y);
        _particleVerts.Add(position.Z);
        _particleVerts.Add(color.X);
        _particleVerts.Add(color.Y);
        _particleVerts.Add(color.Z);
        _particleVerts.Add(color.W);
    }

    private static void CreateVertexArray(GL gl, out uint vao, out uint vbo)
    {
        vao = gl.GenVertexArray();
        gl.BindVertexArray(vao);
        vbo = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);

        const int stride = FloatsPerVertex * sizeof(float);
        unsafe
        {
            gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
            gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
            gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)(6 * sizeof(float)));
        }

        gl.EnableVertexAttribArray(0);
        gl.EnableVertexAttribArray(1);
        gl.EnableVertexAttribArray(2);
        gl.BindVertexArray(0);
    }

    private static uint CreateTexture(GL gl, byte[] pixels, int width, int height, bool linear = false)
    {
        uint texture = gl.GenTexture();
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, texture);

        unsafe
        {
            fixed (byte* p = pixels)
            {
                gl.TexImage2D(
                    TextureTarget.Texture2D,
                    0,
                    InternalFormat.Rgba8,
                    (uint)width,
                    (uint)height,
                    0,
                    PixelFormat.Rgba,
                    PixelType.UnsignedByte,
                    p);
            }
        }

        int filter = (int)(linear ? TextureMinFilter.Linear : TextureMinFilter.Nearest);
        int magFilter = (int)(linear ? TextureMagFilter.Linear : TextureMagFilter.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, filter);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, magFilter);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return texture;
    }

    private static uint CreateProgram(GL gl) => CreateProgram(gl, VertexShaderSource, FragmentShaderSource);

    private static uint CreateProgram(GL gl, string vertexSource, string fragmentSource)
    {
        uint vertex = CompileShader(gl, ShaderType.VertexShader, vertexSource);
        uint fragment = CompileShader(gl, ShaderType.FragmentShader, fragmentSource);

        uint program = gl.CreateProgram();
        gl.AttachShader(program, vertex);
        gl.AttachShader(program, fragment);
        gl.LinkProgram(program);

        gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0)
            throw new InvalidOperationException("Shader link failed: " + gl.GetProgramInfoLog(program));

        gl.DetachShader(program, vertex);
        gl.DetachShader(program, fragment);
        gl.DeleteShader(vertex);
        gl.DeleteShader(fragment);
        return program;
    }

    private static uint CompileShader(GL gl, ShaderType type, string source)
    {
        uint shader = gl.CreateShader(type);
        gl.ShaderSource(shader, source);
        gl.CompileShader(shader);

        gl.GetShader(shader, ShaderParameterName.CompileStatus, out int compiled);
        if (compiled == 0)
            throw new InvalidOperationException($"{type} compile failed: {gl.GetShaderInfoLog(shader)}");

        return shader;
    }

    // ------------------------------------------------------------------ geometry

    private static Vector3 Local(float cx, float baseY, float cz, float sx, float sy, float sz, float lx, float ly, float lz) =>
        new(cx + lx * sx, baseY + ly * sy, cz + lz * sz);

    private static void AddCube(
        List<float> verts,
        float cx, float baseY, float cz,
        float sx, float sy, float sz,
        BlockTexture topTexture, BlockTexture sideTexture)
    {
        var (tu0, tv0, tu1, tv1) = TextureAtlas.UvRect(topTexture);

        // Top (+Y)
        AddQuad(
            verts,
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 1f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 1f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 1f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 1f, -0.5f),
            new Vector3(0, 1, 0),
            (tu0, tv0), (tu1, tv0), (tu1, tv1), (tu0, tv1));

        var (su0, sv0, su1, sv1) = TextureAtlas.UvRect(sideTexture);

        // North (-Z)
        AddQuad(
            verts,
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 0f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 1f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 1f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 0f, -0.5f),
            new Vector3(0, 0, -1),
            (su0, sv0), (su0, sv1), (su1, sv1), (su1, sv0));

        // South (+Z)
        AddQuad(
            verts,
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 0f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 1f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 1f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 0f, 0.5f),
            new Vector3(0, 0, 1),
            (su0, sv0), (su0, sv1), (su1, sv1), (su1, sv0));

        // East (+X)
        AddQuad(
            verts,
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 0f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 1f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 1f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, 0.5f, 0f, 0.5f),
            new Vector3(1, 0, 0),
            (su0, sv0), (su0, sv1), (su1, sv1), (su1, sv0));

        // West (-X)
        AddQuad(
            verts,
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 0f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 1f, 0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 1f, -0.5f),
            Local(cx, baseY, cz, sx, sy, sz, -0.5f, 0f, -0.5f),
            new Vector3(-1, 0, 0),
            (su0, sv0), (su0, sv1), (su1, sv1), (su1, sv0));
    }

    private static void AddQuad(
        List<float> verts,
        Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
        Vector3 normal,
        (float U, float V) uv0, (float U, float V) uv1, (float U, float V) uv2, (float U, float V) uv3)
    {
        PushVertex(verts, p0, normal, uv0);
        PushVertex(verts, p1, normal, uv1);
        PushVertex(verts, p2, normal, uv2);

        PushVertex(verts, p0, normal, uv0);
        PushVertex(verts, p2, normal, uv2);
        PushVertex(verts, p3, normal, uv3);
    }

    private static void PushVertex(List<float> verts, Vector3 position, Vector3 normal, (float U, float V) uv)
    {
        verts.Add(position.X);
        verts.Add(position.Y);
        verts.Add(position.Z);
        verts.Add(normal.X);
        verts.Add(normal.Y);
        verts.Add(normal.Z);
        verts.Add(uv.U);
        verts.Add(uv.V);
    }

    // ------------------------------------------------------------------ capture / dispose

    /// <summary>Dev helper: dumps the current back buffer to a 24-bit BMP.</summary>
    public void CaptureFrame(IWindow window, string path)
    {
        if (_gl is null)
            return;

        var size = window.FramebufferSize;
        int width = size.X;
        int height = size.Y;
        if (width <= 0 || height <= 0)
            return;

        var bgr = new byte[width * height * 3];
        unsafe
        {
            fixed (byte* p = bgr)
            {
                _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
                _gl.ReadPixels(0, 0, (uint)width, (uint)height, PixelFormat.Bgr, PixelType.UnsignedByte, p);
            }
        }

        WriteBmp(path, width, height, bgr);
    }

    private static void WriteBmp(string path, int width, int height, byte[] bgr)
    {
        int rowSize = ((width * 3 + 3) / 4) * 4;
        int imageSize = rowSize * height;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(54 + imageSize);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write((short)24);
        writer.Write(0);
        writer.Write(imageSize);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        var row = new byte[rowSize];
        for (int y = 0; y < height; y++)
        {
            Array.Copy(bgr, y * width * 3, row, 0, width * 3);
            writer.Write(row);
        }
    }

    public void Dispose()
    {
        ReleaseGlResources();
    }

    private void ReleaseGlResources()
    {
        if (_gl is null)
            return;

        GL gl = _gl;
        try
        {
            DeleteIfSet(gl.DeleteTexture, _blockTexture);
            DeleteIfSet(gl.DeleteTexture, _fontTexture);
            DeleteIfSet(gl.DeleteTexture, _iconTexture);
            DeleteIfSet(gl.DeleteTexture, _logoTexture);
            DeleteIfSet(gl.DeleteTexture, _shadowTexture);
            DeleteIfSet(gl.DeleteFramebuffer, _shadowFbo);
            DeleteIfSet(gl.DeleteBuffer, _blockVbo);
            DeleteIfSet(gl.DeleteBuffer, _highlightVbo);
            DeleteIfSet(gl.DeleteBuffer, _hudVbo);
            DeleteIfSet(gl.DeleteBuffer, _particleVbo);
            DeleteIfSet(gl.DeleteVertexArray, _blockVao);
            DeleteIfSet(gl.DeleteVertexArray, _highlightVao);
            DeleteIfSet(gl.DeleteVertexArray, _hudVao);
            DeleteIfSet(gl.DeleteVertexArray, _particleVao);
            DeleteIfSet(gl.DeleteProgram, _program);
            DeleteIfSet(gl.DeleteProgram, _shadowProgram);
            DeleteIfSet(gl.DeleteProgram, _particleProgram);
        }
        catch (Exception ex)
        {
            ClientLog.Write($"[renderer] ReleaseGlResources warning: {ex.GetType().Name}: {ex.Message}");
        }

        _blockTexture = _fontTexture = _iconTexture = _logoTexture = _shadowTexture = 0;
        _shadowFbo = 0;
        _blockVbo = _highlightVbo = _hudVbo = _particleVbo = 0;
        _blockVao = _highlightVao = _hudVao = _particleVao = 0;
        _program = _shadowProgram = _particleProgram = 0;
        _bufferStates.Clear();
        _worldVertexCount = 0;
        _gl = null;

        static void DeleteIfSet(Action<uint> delete, uint id)
        {
            if (id != 0)
                delete(id);
        }
    }

    // ------------------------------------------------------------------ shaders

    private const string VertexShaderSource = """
        #version 330 core
        layout (location = 0) in vec3 aPos;
        layout (location = 1) in vec3 aNormal;
        layout (location = 2) in vec2 aUv;

        uniform mat4 uViewProj;

        out vec3 vNormal;
        out vec2 vUv;
        out vec3 vWorldPos;

        void main()
        {
            vNormal = aNormal;
            vUv = aUv;
            vWorldPos = aPos;
            gl_Position = uViewProj * vec4(aPos, 1.0);
        }
        """;

    private const string FragmentShaderSource = """
        #version 330 core
        in vec3 vNormal;
        in vec2 vUv;
        in vec3 vWorldPos;

        uniform sampler2D uAtlas;
        uniform sampler2D uShadowMap;
        uniform mat4 uLightViewProj;
        uniform vec4 uTint;
        uniform float uEmissive;

        out vec4 FragColor;

        void main()
        {
            vec4 tex = texture(uAtlas, vUv);
            vec3 n = normalize(vNormal);
            vec3 lightDir = normalize(vec3(0.45, 1.0, 0.35));
            float diffuse = max(dot(n, lightDir), 0.0);

            float shadow = 1.0;
            if (uEmissive < 0.5 && diffuse > 0.0)
            {
                vec4 lightSpace = uLightViewProj * vec4(vWorldPos, 1.0);
                vec3 proj = lightSpace.xyz / lightSpace.w * 0.5 + 0.5;
                if (proj.x > 0.0 && proj.x < 1.0 && proj.y > 0.0 && proj.y < 1.0 && proj.z < 1.0)
                {
                    float bias = max(0.0009 * (1.0 - diffuse), 0.00035);
                    float litCount = 0.0;
                    vec2 texel = vec2(1.0 / 2048.0);
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int y = -1; y <= 1; y++)
                        {
                            float depth = texture(uShadowMap, proj.xy + vec2(x, y) * texel).r;
                            litCount += (proj.z - bias <= depth) ? 1.0 : 0.0;
                        }
                    }
                    shadow = litCount / 9.0;
                }
            }

            float shade = 0.42 + 0.58 * diffuse * shadow;
            float lit = mix(shade, 1.0, uEmissive);
            FragColor = vec4(tex.rgb * uTint.rgb * lit, tex.a * uTint.a);
        }
        """;

    private const string ShadowVertexShaderSource = """
        #version 330 core
        layout (location = 0) in vec3 aPos;
        uniform mat4 uViewProj;
        void main()
        {
            gl_Position = uViewProj * vec4(aPos, 1.0);
        }
        """;

    private const string ShadowFragmentShaderSource = """
        #version 330 core
        void main()
        {
        }
        """;

    private const string ParticleVertexShaderSource = """
        #version 330 core
        layout (location = 0) in vec3 aPos;
        layout (location = 1) in vec4 aColor;
        uniform mat4 uViewProj;
        out vec4 vColor;
        void main()
        {
            vColor = aColor;
            gl_Position = uViewProj * vec4(aPos, 1.0);
        }
        """;

    private const string ParticleFragmentShaderSource = """
        #version 330 core
        in vec4 vColor;
        out vec4 FragColor;
        void main()
        {
            FragColor = vColor;
        }
        """;
}
