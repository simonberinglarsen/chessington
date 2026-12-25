using System.Numerics;
using Silk.NET.OpenGL;

namespace Chessington.Client;

// Sky pass + HDR post-processing pipeline: MSAA resolve, bloom, screen-space god rays,
// soft highlight rolloff, colour grade and vignette.
internal sealed partial class VoxelRenderer
{
    private uint _fsVao;
    private uint _skyProgram;
    private uint _brightProgram;
    private uint _blurProgram;
    private uint _rayProgram;
    private uint _rayAccumProgram;
    private uint _composeProgram;
    private uint _fxaaProgram;

    private int _uSkyCamRight;
    private int _uSkyCamUp;
    private int _uSkyCamForward;
    private int _uSkySunDir;
    private int _uSkyTanX;
    private int _uSkyTanY;
    private int _uSkyTime;

    private int _uBrightScene;
    private int _uBrightTexel;
    private int _uBrightThreshold;

    private int _uBlurTex;
    private int _uBlurDir;

    private int _uRayScene;
    private int _uRayTexel;

    private int _uRayAccumRays;
    private int _uRayAccumSunUv;
    private int _uRayAccumSunOn;

    private int _uComposeScene;
    private int _uComposeBloom;
    private int _uComposeRays;
    private int _uComposeRayStrength;
    private int _uComposeBloomStrength;

    private int _uFxaaImage;
    private int _uFxaaTexel;

    private int _uSkyCloudMap;

    private bool _postUseMsaa;
    private int _postSamples = 4;
    private int _postWidth;
    private int _postHeight;
    private int _bloomW;
    private int _bloomH;
    private int _rayW;
    private int _rayH;

    private uint _sceneMsaaFbo;
    private uint _sceneMsaaColorRbo;
    private uint _sceneMsaaDepthRbo;
    private uint _sceneResolveFbo;
    private uint _sceneColorTex;
    private uint _sceneDepthRbo;
    private uint _brightFbo;
    private uint _brightTex;
    private uint _blurFboA;
    private uint _blurTexA;
    private uint _blurFboB;
    private uint _blurTexB;
    private uint _rayFbo;
    private uint _rayTex;
    private uint _rayAccumFbo;
    private uint _rayAccumTex;
    private uint _ldrFbo;
    private uint _ldrTex;

    private void InitializePost(GL gl)
    {
        _fsVao = gl.GenVertexArray();

        _skyProgram = CreateProgram(gl, FullscreenVertexShaderSource, SkyFragmentShaderSource);
        _uSkyCamRight = gl.GetUniformLocation(_skyProgram, "uCamRight");
        _uSkyCamUp = gl.GetUniformLocation(_skyProgram, "uCamUp");
        _uSkyCamForward = gl.GetUniformLocation(_skyProgram, "uCamForward");
        _uSkySunDir = gl.GetUniformLocation(_skyProgram, "uSunDir");
        _uSkyTanX = gl.GetUniformLocation(_skyProgram, "uTanX");
        _uSkyTanY = gl.GetUniformLocation(_skyProgram, "uTanY");
        _uSkyTime = gl.GetUniformLocation(_skyProgram, "uTime");
        _uSkyCloudMap = gl.GetUniformLocation(_skyProgram, "uCloudMap");

        _brightProgram = CreateProgram(gl, FullscreenVertexShaderSource, BrightFragmentShaderSource);
        _uBrightScene = gl.GetUniformLocation(_brightProgram, "uScene");
        _uBrightTexel = gl.GetUniformLocation(_brightProgram, "uTexel");
        _uBrightThreshold = gl.GetUniformLocation(_brightProgram, "uThreshold");

        _blurProgram = CreateProgram(gl, FullscreenVertexShaderSource, BlurFragmentShaderSource);
        _uBlurTex = gl.GetUniformLocation(_blurProgram, "uTex");
        _uBlurDir = gl.GetUniformLocation(_blurProgram, "uDir");

        _rayProgram = CreateProgram(gl, FullscreenVertexShaderSource, RayMaskFragmentShaderSource);
        _uRayScene = gl.GetUniformLocation(_rayProgram, "uScene");
        _uRayTexel = gl.GetUniformLocation(_rayProgram, "uTexel");

        _rayAccumProgram = CreateProgram(gl, FullscreenVertexShaderSource, RayAccumFragmentShaderSource);
        _uRayAccumRays = gl.GetUniformLocation(_rayAccumProgram, "uRays");
        _uRayAccumSunUv = gl.GetUniformLocation(_rayAccumProgram, "uSunUv");
        _uRayAccumSunOn = gl.GetUniformLocation(_rayAccumProgram, "uSunOn");

        _composeProgram = CreateProgram(gl, FullscreenVertexShaderSource, ComposeFragmentShaderSource);
        _uComposeScene = gl.GetUniformLocation(_composeProgram, "uScene");
        _uComposeBloom = gl.GetUniformLocation(_composeProgram, "uBloom");
        _uComposeRays = gl.GetUniformLocation(_composeProgram, "uRays");
        _uComposeRayStrength = gl.GetUniformLocation(_composeProgram, "uRayStrength");
        _uComposeBloomStrength = gl.GetUniformLocation(_composeProgram, "uBloomStrength");

        _fxaaProgram = CreateProgram(gl, FullscreenVertexShaderSource, FxaaFragmentShaderSource);
        _uFxaaImage = gl.GetUniformLocation(_fxaaProgram, "uImage");
        _uFxaaTexel = gl.GetUniformLocation(_fxaaProgram, "uTexel");

        _postWidth = 0;
        _postHeight = 0;
        // MSAA is off by default (FXAA in the compose chain keeps edges smooth at a fraction
        // of the bandwidth on integrated GPUs); CHESSINGTON_MSAA=n can force n samples.
        _postSamples = 0;
        try
        {
            if (int.TryParse(Environment.GetEnvironmentVariable("CHESSINGTON_MSAA"), out int envSamples))
                _postSamples = Math.Clamp(envSamples, 0, 8);
        }
        catch
        {
            _postSamples = 0;
        }
    }

    private void ReleasePostFramebuffers(GL gl)
    {
        DeleteFb(gl, ref _sceneMsaaFbo);
        DeleteRb(gl, ref _sceneMsaaColorRbo);
        DeleteRb(gl, ref _sceneMsaaDepthRbo);
        DeleteFb(gl, ref _sceneResolveFbo);
        DeleteTex(gl, ref _sceneColorTex);
        DeleteRb(gl, ref _sceneDepthRbo);
        DeleteFb(gl, ref _brightFbo);
        DeleteTex(gl, ref _brightTex);
        DeleteFb(gl, ref _blurFboA);
        DeleteTex(gl, ref _blurTexA);
        DeleteFb(gl, ref _blurFboB);
        DeleteTex(gl, ref _blurTexB);
        DeleteFb(gl, ref _rayFbo);
        DeleteTex(gl, ref _rayTex);
        DeleteFb(gl, ref _rayAccumFbo);
        DeleteTex(gl, ref _rayAccumTex);
        DeleteFb(gl, ref _ldrFbo);
        DeleteTex(gl, ref _ldrTex);
        _postWidth = 0;
        _postHeight = 0;

        static void DeleteFb(GL g, ref uint id) { if (id != 0) { g.DeleteFramebuffer(id); id = 0; } }
        static void DeleteRb(GL g, ref uint id) { if (id != 0) { g.DeleteRenderbuffer(id); id = 0; } }
        static void DeleteTex(GL g, ref uint id) { if (id != 0) { g.DeleteTexture(id); id = 0; } }
    }

    private void ReleasePost(GL gl)
    {
        ReleasePostFramebuffers(gl);
        if (_skyProgram != 0) gl.DeleteProgram(_skyProgram);
        if (_brightProgram != 0) gl.DeleteProgram(_brightProgram);
        if (_blurProgram != 0) gl.DeleteProgram(_blurProgram);
        if (_rayProgram != 0) gl.DeleteProgram(_rayProgram);
        if (_rayAccumProgram != 0) gl.DeleteProgram(_rayAccumProgram);
        if (_composeProgram != 0) gl.DeleteProgram(_composeProgram);
        if (_fxaaProgram != 0) gl.DeleteProgram(_fxaaProgram);
        if (_fsVao != 0) gl.DeleteVertexArray(_fsVao);
        _skyProgram = _brightProgram = _blurProgram = _rayProgram = _rayAccumProgram = _composeProgram = _fxaaProgram = 0;
        _fsVao = 0;
        _postUseMsaa = false;
    }

    private void EnsurePostResources(GL gl, int width, int height)
    {
        if (_postWidth == width && _postHeight == height && _sceneResolveFbo != 0)
            return;

        ReleasePostFramebuffers(gl);

        int maxSamples = 1;
        try
        {
            maxSamples = gl.GetInteger((GetPName)0x8D57); // GL_MAX_SAMPLES
        }
        catch
        {
            maxSamples = 1;
        }

        _postWidth = width;
        _postHeight = height;
        _bloomW = Math.Max(1, width / 2);
        _bloomH = Math.Max(1, height / 2);
        _rayW = Math.Max(1, width / 4);
        _rayH = Math.Max(1, height / 4);

        _sceneColorTex = CreatePostColorTexture(gl, width, height);
        _sceneResolveFbo = CreateColorFbo(gl, _sceneColorTex, "scene-resolve");

        _postUseMsaa = maxSamples >= 2 && _postSamples >= 2;
        if (_postUseMsaa)
        {
            int samples = Math.Min(_postSamples, maxSamples);
            try
            {
                _sceneMsaaFbo = gl.GenFramebuffer();
                gl.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneMsaaFbo);

                _sceneMsaaColorRbo = gl.GenRenderbuffer();
                gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _sceneMsaaColorRbo);
                gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)samples, InternalFormat.Rgba16f, (uint)width, (uint)height);
                gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, _sceneMsaaColorRbo);

                _sceneMsaaDepthRbo = gl.GenRenderbuffer();
                gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _sceneMsaaDepthRbo);
                gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)samples, InternalFormat.DepthComponent24, (uint)width, (uint)height);
                gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _sceneMsaaDepthRbo);

                CheckFbo(gl, "scene-msaa");
                ClientLog.Write($"[renderer] HDR scene FBO {width}x{height} MSAA {samples}x");
            }
            catch (Exception ex)
            {
                ClientLog.Write($"[renderer] MSAA scene FBO failed ({ex.Message}); falling back to non-MSAA");
                _postUseMsaa = false;
                if (_sceneMsaaFbo != 0) { gl.DeleteFramebuffer(_sceneMsaaFbo); _sceneMsaaFbo = 0; }
                if (_sceneMsaaColorRbo != 0) { gl.DeleteRenderbuffer(_sceneMsaaColorRbo); _sceneMsaaColorRbo = 0; }
                if (_sceneMsaaDepthRbo != 0) { gl.DeleteRenderbuffer(_sceneMsaaDepthRbo); _sceneMsaaDepthRbo = 0; }
            }
        }

        if (!_postUseMsaa)
        {
            // Non-MSAA path renders straight into the resolve FBO, so it needs a depth buffer.
            _sceneDepthRbo = gl.GenRenderbuffer();
            gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _sceneDepthRbo);
            gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)width, (uint)height);
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneResolveFbo);
            gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _sceneDepthRbo);
            CheckFbo(gl, "scene-resolve-depth");
            ClientLog.Write($"[renderer] HDR scene FBO {width}x{height} (no MSAA)");
        }

        _brightTex = CreatePostColorTexture(gl, _bloomW, _bloomH);
        _brightFbo = CreateColorFbo(gl, _brightTex, "bright");
        _blurTexA = CreatePostColorTexture(gl, _bloomW, _bloomH);
        _blurFboA = CreateColorFbo(gl, _blurTexA, "blur-a");
        _blurTexB = CreatePostColorTexture(gl, _bloomW, _bloomH);
        _blurFboB = CreateColorFbo(gl, _blurTexB, "blur-b");
        _rayTex = CreatePostColorTexture(gl, _rayW, _rayH);
        _rayFbo = CreateColorFbo(gl, _rayTex, "ray-mask");
        _rayAccumTex = CreatePostColorTexture(gl, _rayW, _rayH);
        _rayAccumFbo = CreateColorFbo(gl, _rayAccumTex, "ray-accum");
        _ldrTex = CreateLdrTexture(gl, width, height);
        _ldrFbo = CreateColorFbo(gl, _ldrTex, "ldr");

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
    }

    private static uint CreatePostColorTexture(GL gl, int width, int height)
    {
        uint texture = gl.GenTexture();
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, texture);
        unsafe
        {
            gl.TexImage2D(
                TextureTarget.Texture2D,
                0,
                InternalFormat.Rgba16f,
                (uint)width,
                (uint)height,
                0,
                PixelFormat.Rgba,
                PixelType.Float,
                (void*)0);
        }

        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return texture;
    }

    private static uint CreateLdrTexture(GL gl, int width, int height)
    {
        uint texture = gl.GenTexture();
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, texture);
        unsafe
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
                (void*)0);
        }

        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return texture;
    }

    private static uint CreateColorFbo(GL gl, uint texture, string name)
    {
        uint fbo = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
        CheckFbo(gl, name);
        return fbo;
    }

    private static void CheckFbo(GL gl, string name)
    {
        var status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != (GLEnum)FramebufferStatus.Complete)
            throw new InvalidOperationException($"Post framebuffer '{name}' incomplete: {status}");
    }

    /// <summary>
    /// Tileable 128x128 fbm value-noise map (R8, linear, repeat) used for the drifting sky
    /// clouds and the cloud shadows sweeping across the arena floor.
    /// </summary>
    private static uint CreateCloudMapTexture(GL gl)
    {
        const int size = 128;
        var data = new byte[size * size];

        static float Lattice(int ix, int iz, int period)
        {
            ix = ((ix % period) + period) % period;
            iz = ((iz % period) + period) % period;
            uint h = (uint)(ix * 374761393 + iz * 668265263 + 0x9E3779B9);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }

        static float ValueNoise(float x, float z, int period)
        {
            int ix = (int)MathF.Floor(x);
            int iz = (int)MathF.Floor(z);
            float fx = x - ix;
            float fz = z - iz;
            fx = fx * fx * (3f - 2f * fx);
            fz = fz * fz * (3f - 2f * fz);
            float a = Lattice(ix, iz, period);
            float b = Lattice(ix + 1, iz, period);
            float c = Lattice(ix, iz + 1, period);
            float d = Lattice(ix + 1, iz + 1, period);
            return a + (b - a) * fx + (c - a) * fz + (a - b - c + d) * fx * fz;
        }

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float fx = (x + 0.5f) / size;
                float fz = (y + 0.5f) / size;
                float v = 0f;
                float amp = 0.5f;
                float total = 0f;
                int period = 4;
                for (int o = 0; o < 5; o++)
                {
                    v += amp * ValueNoise(fx * period, fz * period, period);
                    total += amp;
                    amp *= 0.5f;
                    period *= 2;
                }
                v /= total;
                v = Math.Clamp((v - 0.5f) * 1.12f + 0.5f, 0f, 1f);
                data[y * size + x] = (byte)(v * 255f);
            }
        }

        uint texture = gl.GenTexture();
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, texture);
        unsafe
        {
            fixed (byte* p = data)
            {
                gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R8, size, size, 0, PixelFormat.Red, PixelType.UnsignedByte, p);
            }
        }
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        return texture;
    }

    // ------------------------------------------------------------------ sky pass

    private void RenderSky(GL gl, Vector3 eye, Vector3 forward, float fovY, float aspect, float time)
    {
        Vector3 right = Vector3.Cross(forward, Vector3.UnitY);
        if (right.LengthSquared() < 1e-6f)
            right = Vector3.UnitX;
        right = Vector3.Normalize(right);
        Vector3 up = Vector3.Cross(right, forward);
        float tanY = MathF.Tan(fovY * 0.5f);
        float tanX = tanY * aspect;
        Vector3 sunDir = Vector3.Normalize(new Vector3(0.62f, 0.66f, 0.40f));

        gl.Disable(EnableCap.DepthTest);
        gl.DepthMask(false);
        gl.Disable(EnableCap.CullFace);
        gl.Disable(EnableCap.Blend);

        gl.UseProgram(_skyProgram);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _cloudMapTexture);
        gl.Uniform1(_uSkyCloudMap, 0);
        gl.Uniform3(_uSkyCamRight, right.X, right.Y, right.Z);
        gl.Uniform3(_uSkyCamUp, up.X, up.Y, up.Z);
        gl.Uniform3(_uSkyCamForward, forward.X, forward.Y, forward.Z);
        gl.Uniform3(_uSkySunDir, sunDir.X, sunDir.Y, sunDir.Z);
        gl.Uniform1(_uSkyTanX, tanX);
        gl.Uniform1(_uSkyTanY, tanY);
        gl.Uniform1(_uSkyTime, time);

        gl.BindVertexArray(_fsVao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        gl.DepthMask(true);
        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.CullFace);
    }

    // ------------------------------------------------------------------ post-processing

    private void RenderPostProcess(GL gl, int width, int height, Matrix4x4 viewProjection, Vector3 eye, Vector3 forward, Vector3 sunDir, float time)
    {
        // 1) Resolve MSAA into the sampleable HDR scene texture.
        if (_postUseMsaa)
        {
            gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _sceneMsaaFbo);
            gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _sceneResolveFbo);
            gl.BlitFramebuffer(0, 0, width, height, 0, 0, width, height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        }

        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.CullFace);
        gl.Disable(EnableCap.Blend);
        gl.DepthMask(false);

        // 2) Bright-pass extraction at half resolution.
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _brightFbo);
        gl.Viewport(0, 0, (uint)_bloomW, (uint)_bloomH);
        gl.UseProgram(_brightProgram);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _sceneColorTex);
        gl.Uniform1(_uBrightScene, 0);
        gl.Uniform2(_uBrightTexel, 1f / width, 1f / height);
        gl.Uniform1(_uBrightThreshold, 0.86f);
        DrawFullscreen(gl);

        // 3) Separable gaussian blur, two widening iterations for a soft bloom.
        gl.UseProgram(_blurProgram);
        gl.Uniform1(_uBlurTex, 0);
        for (int i = 0; i < 2; i++)
        {
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, _blurFboA);
            gl.Viewport(0, 0, (uint)_bloomW, (uint)_bloomH);
            gl.BindTexture(TextureTarget.Texture2D, i == 0 ? _brightTex : _blurTexB);
            gl.Uniform2(_uBlurDir, 1f / _bloomW, 0f);
            DrawFullscreen(gl);

            gl.BindFramebuffer(FramebufferTarget.Framebuffer, _blurFboB);
            gl.BindTexture(TextureTarget.Texture2D, _blurTexA);
            gl.Uniform2(_uBlurDir, 0f, 1f / _bloomH);
            DrawFullscreen(gl);
        }

        // 4) Soft sky/sun mask at quarter resolution for the god-ray march.
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _rayFbo);
        gl.Viewport(0, 0, (uint)_rayW, (uint)_rayH);
        gl.UseProgram(_rayProgram);
        gl.BindTexture(TextureTarget.Texture2D, _sceneColorTex);
        gl.Uniform1(_uRayScene, 0);
        gl.Uniform2(_uRayTexel, 1f / width, 1f / height);
        DrawFullscreen(gl);

        // 4b) Radial god-ray march at quarter resolution (cheap: ~1/16 of the pixels),
        //     so the full-res compose pass only needs a single tap.
        Vector2 sunUv = new(0.5f, 0.5f);
        bool sunOn = false;
        Vector4 sunClip = Vector4.Transform(new Vector4(eye + sunDir * 100f, 1f), viewProjection);
        if (sunClip.W > 0.001f)
        {
            float sx = sunClip.X / sunClip.W;
            float sy = sunClip.Y / sunClip.W;
            sunUv = new Vector2(sx * 0.5f + 0.5f, sy * 0.5f + 0.5f);
            sunOn = sx > -1.8f && sx < 1.8f && sy > -1.8f && sy < 1.8f;
        }

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _rayAccumFbo);
        gl.Viewport(0, 0, (uint)_rayW, (uint)_rayH);
        gl.UseProgram(_rayAccumProgram);
        gl.BindTexture(TextureTarget.Texture2D, _rayTex);
        gl.Uniform1(_uRayAccumRays, 0);
        gl.Uniform2(_uRayAccumSunUv, sunUv.X, sunUv.Y);
        gl.Uniform1(_uRayAccumSunOn, sunOn ? 1f : 0f);
        DrawFullscreen(gl);

        // 5) Compose into the LDR buffer: scene + bloom + god rays + grade (3 taps/pixel).
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _ldrFbo);
        gl.Viewport(0, 0, (uint)width, (uint)height);
        gl.UseProgram(_composeProgram);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _sceneColorTex);
        gl.ActiveTexture(TextureUnit.Texture1);
        gl.BindTexture(TextureTarget.Texture2D, _blurTexB);
        gl.ActiveTexture(TextureUnit.Texture2);
        gl.BindTexture(TextureTarget.Texture2D, _rayAccumTex);
        gl.Uniform1(_uComposeScene, 0);
        gl.Uniform1(_uComposeBloom, 1);
        gl.Uniform1(_uComposeRays, 2);
        gl.Uniform1(_uComposeRayStrength, 0.58f);
        gl.Uniform1(_uComposeBloomStrength, 0.52f);
        DrawFullscreen(gl);

        // 6) FXAA edge smoothing to the default framebuffer (much cheaper than MSAA at 1080p+).
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        gl.Viewport(0, 0, (uint)width, (uint)height);
        gl.UseProgram(_fxaaProgram);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _ldrTex);
        gl.Uniform1(_uFxaaImage, 0);
        gl.Uniform2(_uFxaaTexel, 1f / width, 1f / height);
        DrawFullscreen(gl);

        // Restore state for the HUD pass.
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.DepthMask(true);
        gl.Enable(EnableCap.DepthTest);
        gl.Enable(EnableCap.CullFace);
    }

    private void DrawFullscreen(GL gl)
    {
        gl.BindVertexArray(_fsVao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
    }

    // ------------------------------------------------------------------ shaders

    private const string FullscreenVertexShaderSource = """
        #version 330 core
        out vec2 vUv;
        void main()
        {
            vec2 p = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);
            vUv = p * 0.5 + 0.5;
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    private const string SkyFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform vec3 uCamRight;
        uniform vec3 uCamUp;
        uniform vec3 uCamForward;
        uniform vec3 uSunDir;
        uniform float uTanX;
        uniform float uTanY;
        uniform float uTime;
        uniform sampler2D uCloudMap;
        out vec4 FragColor;

        void main()
        {
            vec2 ndc = vUv * 2.0 - 1.0;
            vec3 dir = normalize(uCamForward + uCamRight * (ndc.x * uTanX) + uCamUp * (ndc.y * uTanY));
            float h = clamp(dir.y, -0.2, 1.0);

            vec3 zenith = vec3(0.10, 0.33, 0.78);
            vec3 mid = vec3(0.38, 0.64, 0.93);
            vec3 horizon = vec3(0.80, 0.89, 0.97);
            vec3 ground = vec3(0.62, 0.76, 0.86);

            vec3 sky = mix(horizon, mid, smoothstep(0.0, 0.24, h));
            sky = mix(sky, zenith, smoothstep(0.20, 0.88, h));
            if (dir.y < 0.0)
                sky = mix(horizon, ground, smoothstep(0.0, -0.15, dir.y));

            float sd = max(dot(dir, uSunDir), 0.0);
            vec3 sunCol = vec3(1.0, 0.88, 0.66);
            sky += sunCol * (pow(sd, 8.0) * 0.18 + pow(sd, 64.0) * 0.50);
            float disc = smoothstep(0.9991, 0.99955, sd);
            sky += vec3(3.8, 3.2, 2.1) * disc;

            // Chunky drifting voxel clouds: quantise to a cell grid, then read a precomputed
            // tileable noise texture (two taps instead of per-pixel fbm maths).
            if (dir.y > 0.015)
            {
                vec2 p = dir.xz / (dir.y + 0.06) * 1.35 + vec2(uTime * 0.030, uTime * 0.010);
                vec2 cell = floor(p * 8.0) / 8.0;
                vec2 uv = cell * vec2(0.39, 0.44);
                float n = texture(uCloudMap, uv).r;
                float cover = smoothstep(0.50, 0.66, n);
                if (cover > 0.001)
                {
                    float shadowN = texture(uCloudMap, uv + vec2(0.37, 0.13)).r;
                    float lit = clamp(0.62 + (n - shadowN) * 2.6, 0.25, 1.0);
                    vec3 cloudCol = mix(vec3(0.60, 0.69, 0.83), vec3(1.10, 1.06, 0.99), lit);
                    cloudCol += sunCol * pow(sd, 16.0) * 0.55;
                    float fade = smoothstep(0.0, 0.13, dir.y);
                    sky = mix(sky, cloudCol, cover * fade * 0.85);
                }
            }
            else
            {
                // Looking down: a soft sea of clouds far below (floating-island feeling).
                vec2 p = dir.xz / (-dir.y + 0.12) * 1.1 + vec2(uTime * 0.018, uTime * 0.006);
                vec2 cell = floor(p * 5.0) / 5.0;
                float n = texture(uCloudMap, cell * vec2(0.42, 0.38)).r;
                vec3 sea = mix(vec3(0.60, 0.72, 0.88), vec3(0.92, 0.95, 0.99), smoothstep(0.38, 0.68, n));
                sea += sunCol * pow(sd, 6.0) * 0.10;
                sky = mix(sky, sea, smoothstep(0.0, -0.22, dir.y) * 0.55);
            }

            FragColor = vec4(sky, 1.0);
        }
        """;

    private const string BrightFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uScene;
        uniform vec2 uTexel;
        uniform float uThreshold;
        out vec4 FragColor;

        void main()
        {
            vec3 c = texture(uScene, vUv + uTexel * vec2(-0.5, -0.5)).rgb
                   + texture(uScene, vUv + uTexel * vec2( 0.5, -0.5)).rgb
                   + texture(uScene, vUv + uTexel * vec2(-0.5,  0.5)).rgb
                   + texture(uScene, vUv + uTexel * vec2( 0.5,  0.5)).rgb;
            c *= 0.25;
            float br = max(c.r, max(c.g, c.b));
            float k = max(br - uThreshold, 0.0) / max(br, 1e-4);
            FragColor = vec4(c * k, 1.0);
        }
        """;

    private const string BlurFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uTex;
        uniform vec2 uDir;
        out vec4 FragColor;

        void main()
        {
            vec3 c = texture(uTex, vUv).rgb * 0.227027;
            c += texture(uTex, vUv + uDir * 1.384615).rgb * 0.316216;
            c += texture(uTex, vUv - uDir * 1.384615).rgb * 0.316216;
            c += texture(uTex, vUv + uDir * 3.230769).rgb * 0.070270;
            c += texture(uTex, vUv - uDir * 3.230769).rgb * 0.070270;
            FragColor = vec4(c, 1.0);
        }
        """;

    private const string RayMaskFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uScene;
        uniform vec2 uTexel;
        out vec4 FragColor;

        void main()
        {
            vec3 c = vec3(0.0);
            c += texture(uScene, vUv + uTexel * vec2(-1.0, -1.0)).rgb;
            c += texture(uScene, vUv + uTexel * vec2( 1.0, -1.0)).rgb;
            c += texture(uScene, vUv + uTexel * vec2(-1.0,  1.0)).rgb;
            c += texture(uScene, vUv + uTexel * vec2( 1.0,  1.0)).rgb;
            c *= 0.25;
            // Only bright sky / sun pixels feed the shafts; world geometry occludes them.
            float skyMask = smoothstep(0.015, 0.14, c.b - c.r);
            float lum = dot(c, vec3(0.299, 0.587, 0.114));
            vec3 mask = c * skyMask * smoothstep(0.55, 0.90, lum);
            FragColor = vec4(mask, 1.0);
        }
        """;

    private const string RayAccumFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uRays;
        uniform vec2 uSunUv;
        uniform float uSunOn;
        out vec4 FragColor;

        void main()
        {
            if (uSunOn < 0.5)
            {
                FragColor = vec4(0.0);
                return;
            }

            vec2 delta = (uSunUv - vUv) / 24.0;
            vec2 uv = vUv;
            float w = 1.0;
            float wsum = 0.0;
            vec3 acc = vec3(0.0);
            for (int i = 0; i < 24; i++)
            {
                uv += delta;
                acc += texture(uRays, clamp(uv, 0.0, 1.0)).rgb * w;
                wsum += w;
                w *= 0.955;
            }
            acc /= max(wsum, 1e-4);
            FragColor = vec4(acc * vec3(1.0, 0.86, 0.62), 1.0);
        }
        """;

    private const string FxaaFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uImage;
        uniform vec2 uTexel;
        out vec4 FragColor;

        float luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

        void main()
        {
            vec3 rgbM = texture(uImage, vUv).rgb;
            float lumaM = luma(rgbM);

            float lumaNW = luma(texture(uImage, vUv + vec2(-1.0, -1.0) * uTexel).rgb);
            float lumaNE = luma(texture(uImage, vUv + vec2( 1.0, -1.0) * uTexel).rgb);
            float lumaSW = luma(texture(uImage, vUv + vec2(-1.0,  1.0) * uTexel).rgb);
            float lumaSE = luma(texture(uImage, vUv + vec2( 1.0,  1.0) * uTexel).rgb);

            float lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
            float lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
            if (lumaMax - lumaMin < 0.045)
            {
                FragColor = vec4(rgbM, 1.0);
                return;
            }

            vec2 dir = vec2(-((lumaNW + lumaNE) - (lumaSW + lumaSE)),
                             ((lumaNW + lumaSW) - (lumaNE + lumaSE)));
            float dirReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.03125, 0.0078125);
            float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
            dir = clamp(dir * rcpDirMin, vec2(-8.0), vec2(8.0)) * uTexel;

            vec3 rgbA = 0.5 * (texture(uImage, vUv + dir * (1.0 / 3.0 - 0.5)).rgb
                             + texture(uImage, vUv + dir * (2.0 / 3.0 - 0.5)).rgb);
            vec3 rgbB = rgbA * 0.5 + 0.25 * (texture(uImage, vUv + dir * -0.5).rgb
                                           + texture(uImage, vUv + dir * 0.5).rgb);
            float lumaB = luma(rgbB);
            vec3 rgb = (lumaB < lumaMin || lumaB > lumaMax) ? rgbA : rgbB;
            FragColor = vec4(rgb, 1.0);
        }
        """;

    private const string ComposeFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uScene;
        uniform sampler2D uBloom;
        uniform sampler2D uRays;
        uniform float uRayStrength;
        uniform float uBloomStrength;
        out vec4 FragColor;

        void main()
        {
            vec3 c = texture(uScene, vUv).rgb;
            vec3 bloom = texture(uBloom, vUv).rgb;
            vec3 rays = texture(uRays, vUv).rgb;

            c += bloom * uBloomStrength + rays * uRayStrength;

            // Soft highlight rolloff keeps bright sparks and sunlit stone from clipping hard.
            c = c / (1.0 + max(c - 0.80, 0.0) * 0.45);

            // Gentle grade: slight saturation boost and warm highlights / cool shadows.
            float lum = dot(c, vec3(0.299, 0.587, 0.114));
            c = mix(vec3(lum), c, 1.10);
            c *= vec3(1.02, 1.005, 0.985);

            // Vignette.
            vec2 q = vUv - 0.5;
            float vig = smoothstep(0.88, 0.30, length(q * vec2(1.0, 0.85)));
            c *= mix(0.80, 1.0, vig);

            FragColor = vec4(clamp(c, 0.0, 1.0), 1.0);
        }
        """;
}
