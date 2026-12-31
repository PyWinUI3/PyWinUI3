using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using WinRT;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// D3D11 三维视口，宿主在 <see cref="SwapChainPanel"/> 上直接呈现。
///
/// 与 Canvas2D 的根本区别：这里是真的 GPU 管线，有深度缓冲与可切换的着色模型
/// （Lambert / Blinn-Phong / 无光照 / 法线可视化），支持 UV 纹理、材质参数、
/// 点光源、线框与混合。渲染循环完全在 C# 里跑，不经过 Python。
///
/// Python 只描述场景（网格 / 材质 / 相机 / 灯光），改场景才发一条 patch；
/// 自转这类每帧变化由宿主自己算，不产生跨进程流量。
/// </summary>
internal static class Viewport3DSupport
{
    // 着色模型编号，与 Python/协议侧约定一致
    private const int ShadeLambert = 0;
    private const int ShadePhong = 1;
    private const int ShadeUnlit = 2;
    private const int ShadeNormals = 3;

    private const string ShaderSource = """
        cbuffer Constants : register(b0)
        {
            float4x4 WorldViewProj;
            float4x4 World;
            float4   LightDirection;   // xyz 方向, w 高光指数 Shininess
            float4   BaseColor;        // rgb 基础色, a 不透明度
            float4   LightColor;       // rgb 主光颜色, a 主光强度
            float4   AmbientColor;     // rgb 环境光
            float4   SpecularColor;    // rgb 高光色, a 高光强度
            float4   PointLightPos;    // xyz 位置, w 半径(<=0 关闭)
            float4   PointLightColor;  // rgb 颜色, a 强度
            float4   EyePosition;      // xyz 视点, w 平面着色开关
            float4   Environment;      // rgb 天空色, a 天空强度
            float4   GroundRim;        // rgb 地面色, a 边缘光强度
            float4   Params;           // x 模型, y 有纹理, z 纹理U缩放, w 纹理V缩放
        };

        Texture2D AlbedoTex : register(t0);
        SamplerState LinearSampler : register(s0);

        struct VSInput
        {
            float3 Position : POSITION;
            float3 Normal   : NORMAL;
            float2 UV       : TEXCOORD;
        };

        struct PSInput
        {
            float4 Position : SV_POSITION;
            float3 Normal   : NORMAL;
            float2 UV       : TEXCOORD;
            float3 WorldPos : TEXCOORD1;
        };

        PSInput VSMain(VSInput input)
        {
            PSInput o;
            o.Position  = mul(float4(input.Position, 1.0), WorldViewProj);
            o.Normal    = mul(input.Normal, (float3x3)World);
            o.UV        = float2(input.UV.x * Params.z, input.UV.y * Params.w);
            o.WorldPos  = mul(float4(input.Position, 1.0), World).xyz;
            return o;
        }

        float4 PSMain(PSInput input) : SV_TARGET
        {
            int mode = (int)Params.x;
            float3 n = normalize(input.Normal);
            // EyePosition.w 携带平面着色开关：用屏幕空间导数求当前三角形的面法线，
            // 锐利棱角不会被相邻面的平均法线抹圆。
            if (EyePosition.w > 0.5)
            {
                float3 faceN = normalize(cross(ddy(input.WorldPos), ddx(input.WorldPos)));
                if (dot(faceN, n) < 0.0) faceN = -faceN;
                n = faceN;
            }
            if (mode == 3)
            {
                return float4(n * 0.5 + 0.5, 1.0);
            }

            float3 albedo = BaseColor.rgb;
            float alpha = BaseColor.a;
            if (Params.y > 0.5)
            {
                float4 texel = AlbedoTex.Sample(LinearSampler, input.UV);
                albedo *= texel.rgb;
                alpha *= texel.a;
            }

            if (mode == 2)
            {
                return float4(albedo, alpha);
            }

            float3 l = normalize(-LightDirection.xyz);
            float ndl = saturate(dot(n, l));
            // 半球环境光：法线朝上取天空色、朝下取地面色，背光面不再是一片均匀死色
            float hemi = n.y * 0.5 + 0.5;
            float3 ambient = lerp(GroundRim.rgb * AmbientColor.rgb,
                                  Environment.rgb * Environment.a, hemi);
            float3 color = albedo * (ambient + LightColor.rgb * LightColor.a * ndl);

            // 边缘光：视线掠射角处提亮，勾出背光面的轮廓
            if (GroundRim.a > 0.0)
            {
                float3 v = normalize(EyePosition.xyz - input.WorldPos);
                float rim = pow(1.0 - saturate(dot(n, v)), 3.0);
                color += Environment.rgb * GroundRim.a * rim;
            }

            if (PointLightPos.w > 0.0)
            {
                float3 delta = PointLightPos.xyz - input.WorldPos;
                float dist = length(delta);
                float falloff = saturate(1.0 - dist / PointLightPos.w);
                float pndl = saturate(dot(n, delta / max(dist, 0.001)));
                color += albedo * PointLightColor.rgb * PointLightColor.a * pndl * falloff;
            }

            if (mode == 1 && SpecularColor.a > 0.0)
            {
                float3 v = normalize(EyePosition.xyz - input.WorldPos);
                float3 h = normalize(l + v);
                float spec = pow(saturate(dot(n, h)), max(LightDirection.w, 1.0));
                color += SpecularColor.rgb * SpecularColor.a * spec * saturate(ndl);
            }

            return float4(color, alpha);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 WorldViewProj;
        public Matrix4x4 World;
        public Vector4 LightDirection;
        public Vector4 BaseColor;
        public Vector4 LightColor;
        public Vector4 AmbientColor;
        public Vector4 SpecularColor;
        public Vector4 PointLightPos;
        public Vector4 PointLightColor;
        public Vector4 EyePosition;
        public Vector4 Environment;
        public Vector4 GroundRim;
        public Vector4 Params;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public float X, Y, Z;
        public float NX, NY, NZ;
        public float U, V;

        public Vertex(float x, float y, float z, float nx = 0, float ny = 0, float nz = 0, float u = 0, float v = 0)
        {
            X = x; Y = y; Z = z;
            NX = nx; NY = ny; NZ = nz;
            U = u; V = v;
        }
    }

    [ComImport]
    [Guid("63aad0b8-7c24-40ff-85a8-640d944cc325")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISwapChainPanelNative
    {
        [PreserveSig]
        int SetSwapChain(IntPtr swapChain);
    }

    private sealed class Device
    {
        public ID3D11Device D3D = null!;
        public ID3D11DeviceContext Context = null!;
        public IDXGISwapChain1 SwapChain = null!;
        public ID3D11RenderTargetView? RenderTarget;
        public ID3D11Texture2D? DepthTexture;
        public ID3D11DepthStencilView? DepthView;

        // MSAA: render to multisampled offscreen target, resolve to single-sampled backbuffer
        public ID3D11Texture2D? MsaaColor;
        public ID3D11Texture2D? MsaaDepth;
        public uint MsaaCount = 1;
        public uint MsaaQuality;

        public ID3D11VertexShader? VertexShader;
        public ID3D11PixelShader? PixelShader;
        public ID3D11InputLayout? InputLayout;
        public ID3D11Buffer? ConstantBuffer;

        public ID3D11Buffer? VertexBuffer;
        public ID3D11Buffer? IndexBuffer;
        public int IndexCount;

        // 材质与光照（默认保持旧版观感）
        public Vector4 BaseColor = new(0.31f, 0.76f, 0.97f, 1f);
        public Vector4 LightDirection = new(0.4f, -0.7f, -0.6f, 0f);
        public Vector4 LightColor = new(1f, 1f, 1f, 0.68f);
        public Vector4 AmbientColor = new(0.32f, 0.32f, 0.32f, 0f);
        public Vector4 Environment = new(0.55f, 0.68f, 0.85f, 0.35f); // rgb 天空色, a 强度
        public Vector4 GroundRim = new(0.18f, 0.20f, 0.26f, 0.25f);   // rgb 地面色, a 边缘光强度
        public Vector4 SpecularColor = new(1f, 1f, 1f, 0f);
        public Vector4 PointLightPos = new(0f, 0f, 0f, 0f);
        public Vector4 PointLightColor = new(1f, 1f, 1f, 0f);
        public float Shininess = 32f;
        public int ShadeMode = ShadeLambert;
        public bool FlatShading = true;
        public float TexScaleU = 1f;
        public float TexScaleV = 1f;
        public Color4 ClearColor = new(0.09f, 0.10f, 0.13f, 1f);
        public bool Wireframe;
        public CullMode Cull = CullMode.Back;

        // 纹理
        public ID3D11Texture2D? Texture;
        public ID3D11ShaderResourceView? TextureView;
        public ID3D11SamplerState? Sampler;
        public bool HasTexture;

        // 状态对象
        public ID3D11RasterizerState? SolidState;
        public ID3D11RasterizerState? WireState;
        public ID3D11RasterizerState? SolidNoCullState;
        public ID3D11RasterizerState? WireNoCullState;
        public ID3D11BlendState? BlendState;

        public int Width;
        public int Height;

        /// <summary>自转累计角度（度），由宿主按时间推进。</summary>
        public double Spin;
        public long LastTick;
    }

    private static readonly Dictionary<SwapChainPanel, Device> Devices = new();
    private static readonly Dictionary<SwapChainPanel, JsonObject> PendingMeshes = new();
    private static readonly Dictionary<SwapChainPanel, JsonObject> Materials = new();
    private static readonly Dictionary<SwapChainPanel, JsonObject> Cameras = new();
    private static bool _renderingHooked;

    public static SwapChainPanel Create()
    {
        var panel = new SwapChainPanel();
        panel.Loaded += (_, _) => Attach(panel);
        panel.Unloaded += (_, _) => Detach(panel);
        panel.SizeChanged += (_, _) => Resize(panel);
        return panel;
    }

    public static void SetMesh(SwapChainPanel panel, JsonObject mesh)
    {
        // 设备可能还没建好（panel 未 Loaded），先缓存，渲染线程里再上传
        PendingMeshes[panel] = mesh;
    }

    public static void SetMaterial(SwapChainPanel panel, JsonObject material)
    {
        Materials[panel] = material;
    }

    public static void SetCamera(SwapChainPanel panel, JsonObject camera)
    {
        Cameras[panel] = camera;
    }

    private static void Attach(SwapChainPanel panel)
    {
        if (Devices.ContainsKey(panel))
        {
            return;
        }

        try
        {
            Devices[panel] = CreateDevice(panel);

            if (!_renderingHooked)
            {
                CompositionTarget.Rendering += OnRendering;
                _renderingHooked = true;
            }
        }
        catch (Exception ex)
        {
            HostLog.Write(ex, "Viewport3D.Attach");
        }
    }

    private static void Detach(SwapChainPanel panel)
    {
        if (Devices.Remove(panel, out var device))
        {
            try
            {
                device.VertexBuffer?.Dispose();
                device.IndexBuffer?.Dispose();
                device.ConstantBuffer?.Dispose();
                device.InputLayout?.Dispose();
                device.VertexShader?.Dispose();
                device.PixelShader?.Dispose();
                device.TextureView?.Dispose();
                device.Texture?.Dispose();
                device.Sampler?.Dispose();
                device.SolidState?.Dispose();
                device.WireState?.Dispose();
                device.SolidNoCullState?.Dispose();
                device.WireNoCullState?.Dispose();
                device.BlendState?.Dispose();
                device.MsaaColor?.Dispose();
                device.MsaaDepth?.Dispose();
                device.DepthView?.Dispose();
                device.DepthTexture?.Dispose();
                device.RenderTarget?.Dispose();
                device.SwapChain.Dispose();
                device.Context.Dispose();
                device.D3D.Dispose();
            }
            catch
            {
                // 释放失败不影响后续，进程退出时统一回收
            }
        }

        PendingMeshes.Remove(panel);
        Materials.Remove(panel);
        Cameras.Remove(panel);
    }

    private static Device CreateDevice(SwapChainPanel panel)
    {
        var width = Math.Max(1, (int)panel.ActualWidth);
        var height = Math.Max(1, (int)panel.ActualHeight);

        FeatureLevel[] levels =
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
        };

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            levels,
            out ID3D11Device? d3d,
            out FeatureLevel _);
        if (d3d is null)
        {
            throw new InvalidOperationException("D3D11CreateDevice 失败：设备为空");
        }

        var d3dDevice = d3d;
        var context = d3dDevice.ImmediateContext;
        if (context is null)
        {
            throw new InvalidOperationException("D3D11 设备没有可用上下文");
        }

        using var dxgiDevice = d3d.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        var desc = new SwapChainDescription1
        {
            Width = (uint)width,
            Height = (uint)height,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
            Flags = SwapChainFlags.None,
        };

        var swapChain = factory.CreateSwapChainForComposition(d3d, desc);

        var native = panel.As<ISwapChainPanelNative>();
        native.SetSwapChain(swapChain.NativePointer);

        var device = new Device
        {
            D3D = d3dDevice,
            Context = context,
            SwapChain = swapChain,
            Width = width,
            Height = height,
        };

        CreateDeviceResources(device);
        CreateSizeDependentResources(device);
        return device;
    }

    private static void CreateDeviceResources(Device device)
    {
        var vsCode = CompileShader(ShaderSource, "VSMain", "vs_5_0");
        var psCode = CompileShader(ShaderSource, "PSMain", "ps_5_0");

        device.VertexShader = device.D3D.CreateVertexShader(vsCode);
        device.PixelShader = device.D3D.CreatePixelShader(psCode);

        var elements = new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
            new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 24, 0),
        };

        device.InputLayout = device.D3D.CreateInputLayout(elements, vsCode);

        // 4x MSAA: only enable when both color and depth formats support it
        var colorLevels = device.D3D.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 4);
        var depthLevels = device.D3D.CheckMultisampleQualityLevels(Format.D24_UNorm_S8_UInt, 4);
        if (colorLevels > 0 && depthLevels > 0)
        {
            device.MsaaCount = 4;
            device.MsaaQuality = Math.Min(colorLevels, depthLevels) - 1;
        }

        device.ConstantBuffer = device.D3D.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<Constants>(),
            BindFlags.ConstantBuffer,
            ResourceUsage.Default,
            CpuAccessFlags.None,
            ResourceOptionFlags.None,
            0));

        device.Sampler = device.D3D.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Wrap,
            AddressV = TextureAddressMode.Wrap,
            AddressW = TextureAddressMode.Wrap,
            MaxAnisotropy = 1,
            ComparisonFunc = Vortice.Direct3D11.ComparisonFunction.Never,
        });

        var rasterBase = new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.Back,
            // WinUI 的常见网格（含 examples/16 的二十面体）用逆时针绕序，
            // CCW 为正面才能正确剔除背面；设 false 会把整个几何体剔掉。
            FrontCounterClockwise = true,
            DepthBias = 0,
            DepthBiasClamp = 0f,
            SlopeScaledDepthBias = 0f,
            DepthClipEnable = true,
            ScissorEnable = false,
            MultisampleEnable = false,
            AntialiasedLineEnable = false,
        };
        device.SolidState = device.D3D.CreateRasterizerState(rasterBase);
        device.SolidNoCullState = device.D3D.CreateRasterizerState(CopyRaster(rasterBase, FillMode.Solid, CullMode.None));
        device.WireState = device.D3D.CreateRasterizerState(CopyRaster(rasterBase, FillMode.Wireframe, CullMode.Back));
        device.WireNoCullState = device.D3D.CreateRasterizerState(CopyRaster(rasterBase, FillMode.Wireframe, CullMode.None));

        var blendDesc = new BlendDescription
        {
            AlphaToCoverageEnable = false,
            IndependentBlendEnable = false,
        };
        blendDesc.RenderTarget.AsSpan()[0] = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.SourceAlpha,
            DestinationBlend = Blend.InverseSourceAlpha,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = Blend.InverseSourceAlpha,
            BlendOperationAlpha = BlendOperation.Add,
        };
        device.BlendState = device.D3D.CreateBlendState(blendDesc);
    }

    private static RasterizerDescription CopyRaster(RasterizerDescription source, FillMode fill, CullMode cull) => new()
    {
        FillMode = fill,
        CullMode = cull,
        FrontCounterClockwise = source.FrontCounterClockwise,
        DepthBias = source.DepthBias,
        DepthBiasClamp = source.DepthBiasClamp,
        SlopeScaledDepthBias = source.SlopeScaledDepthBias,
        DepthClipEnable = source.DepthClipEnable,
        ScissorEnable = source.ScissorEnable,
        MultisampleEnable = source.MultisampleEnable,
        AntialiasedLineEnable = source.AntialiasedLineEnable,
    };

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
    private static extern int D3DCompile(
        byte[] pSrcData,
        UIntPtr srcDataSize,
        string? pSourceName,
        IntPtr pDefines,
        IntPtr pInclude,
        string pEntrypoint,
        string pTarget,
        uint flags1,
        uint flags2,
        out IntPtr ppCode,
        out IntPtr ppErrorMsgs);

    [ComImport]
    [Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob
    {
        [PreserveSig]
        IntPtr GetBufferPointer();

        [PreserveSig]
        UIntPtr GetBufferSize();
    }

    private static byte[] CompileShader(string source, string entryPoint, string profile)
    {
        var bytes = Encoding.ASCII.GetBytes(source);

        var hr = D3DCompile(
            bytes,
            (UIntPtr)(uint)bytes.Length,
            "uniiewinui3-viewport",
            IntPtr.Zero,
            IntPtr.Zero,
            entryPoint,
            profile,
            0,
            0,
            out var codePtr,
            out var errorPtr);

        if (hr != 0)
        {
            var message = errorPtr != IntPtr.Zero
                ? Marshal.PtrToStringAnsi(errorPtr) ?? $"HRESULT 0x{hr:X8}"
                : $"HRESULT 0x{hr:X8}";

            throw new InvalidOperationException($"着色器 {entryPoint} 编译失败: {message}");
        }

        try
        {
            var blob = (ID3DBlob)Marshal.GetObjectForIUnknown(codePtr);
            var size = (int)blob.GetBufferSize();
            var data = new byte[size];
            Marshal.Copy(blob.GetBufferPointer(), data, 0, size);
            return data;
        }
        finally
        {
            if (codePtr != IntPtr.Zero)
            {
                Marshal.Release(codePtr);
            }

            if (errorPtr != IntPtr.Zero)
            {
                Marshal.Release(errorPtr);
            }
        }
    }

    private static void CreateSizeDependentResources(Device device)
    {
        device.RenderTarget?.Dispose();
        device.DepthView?.Dispose();
        device.DepthTexture?.Dispose();
        device.MsaaColor?.Dispose();
        device.MsaaDepth?.Dispose();
        device.MsaaColor = null;
        device.MsaaDepth = null;

        var sampleDesc = new SampleDescription(device.MsaaCount, device.MsaaQuality);

        if (device.MsaaCount > 1)
        {
            device.MsaaColor = device.D3D.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)device.Width,
                Height = (uint)device.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = sampleDesc,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget,
            });
            device.RenderTarget = device.D3D.CreateRenderTargetView(device.MsaaColor);

            device.MsaaDepth = device.D3D.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)device.Width,
                Height = (uint)device.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.D24_UNorm_S8_UInt,
                SampleDescription = sampleDesc,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.DepthStencil,
            });
            device.DepthTexture = device.MsaaDepth;
        }
        else
        {
            using var backBuffer = device.SwapChain.GetBuffer<ID3D11Texture2D>(0);
            device.RenderTarget = device.D3D.CreateRenderTargetView(backBuffer);

            device.DepthTexture = device.D3D.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)device.Width,
                Height = (uint)device.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.D24_UNorm_S8_UInt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.DepthStencil,
            });
        }

        device.DepthView = device.D3D.CreateDepthStencilView(device.DepthTexture);
    }

    /// <summary>Resolve MSAA offscreen texture to backbuffer before Present.</summary>
    private static void ResolveAndPresent(Device device)
    {
        if (device.MsaaCount > 1 && device.MsaaColor is not null)
        {
            using var backBuffer = device.SwapChain.GetBuffer<ID3D11Texture2D>(0);
            device.Context.ResolveSubresource(backBuffer, 0, device.MsaaColor, 0, Format.B8G8R8A8_UNorm);
        }

        device.SwapChain.Present(1, PresentFlags.None);
    }

    private static void Resize(SwapChainPanel panel)
    {
        if (!Devices.TryGetValue(panel, out var device))
        {
            return;
        }

        var width = Math.Max(1, (int)panel.ActualWidth);
        var height = Math.Max(1, (int)panel.ActualHeight);

        if (width == device.Width && height == device.Height)
        {
            return;
        }

        try
        {
            device.Context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            device.RenderTarget?.Dispose();
            device.RenderTarget = null;

            device.SwapChain.ResizeBuffers(2, (uint)width, (uint)height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);

            device.Width = width;
            device.Height = height;
            CreateSizeDependentResources(device);
        }
        catch (Exception ex)
        {
            HostLog.Write(ex, "Viewport3D.Resize");
        }
    }

    private static void OnRendering(object? sender, object args)
    {
        foreach (var (panel, device) in Devices)
        {
            if (device.RenderTarget is null || device.DepthView is null)
            {
                continue;
            }

            try
            {
                UploadPendingMesh(panel, device);
                ApplyPendingMaterial(panel, device);
                Render(panel, device);
            }
            catch (Exception ex)
            {
                HostLog.Write(ex, "Viewport3D.Render");
            }
        }
    }

    /// <summary>把 Python 下发的顶点/索引上传成 GPU buffer，只在场景变化时发生。</summary>
    private static void UploadPendingMesh(SwapChainPanel panel, Device device)
    {
        if (!PendingMeshes.Remove(panel, out var mesh))
        {
            return;
        }

        if (mesh["vertices"] is not JsonArray vertexArray || vertexArray.Count < 3)
        {
            return;
        }

        var vertices = new List<Vertex>(vertexArray.Count);
        for (var i = 0; i < vertexArray.Count; i++)
        {
            if (mesh["uv"] is JsonArray uvArray && i < uvArray.Count &&
                uvArray[i] is JsonArray uv && uv.Count >= 2 &&
                vertexArray[i] is JsonArray point && point.Count >= 3)
            {
                vertices.Add(new Vertex(
                    (float)(ValueParsers.AsDouble(point[0]) ?? 0),
                    (float)(ValueParsers.AsDouble(point[1]) ?? 0),
                    (float)(ValueParsers.AsDouble(point[2]) ?? 0),
                    u: (float)(ValueParsers.AsDouble(uv[0]) ?? 0),
                    v: (float)(ValueParsers.AsDouble(uv[1]) ?? 0)));
            }
            else if (vertexArray[i] is JsonArray p && p.Count >= 3)
            {
                vertices.Add(new Vertex(
                    (float)(ValueParsers.AsDouble(p[0]) ?? 0),
                    (float)(ValueParsers.AsDouble(p[1]) ?? 0),
                    (float)(ValueParsers.AsDouble(p[2]) ?? 0)));
            }
        }

        var indices = new List<uint>();
        if (mesh["indices"] is JsonArray indexArray)
        {
            foreach (var item in indexArray)
            {
                if (ValueParsers.AsInt(item) is { } index && index >= 0)
                {
                    indices.Add((uint)index);
                }
            }
        }

        if (vertices.Count < 3 || indices.Count < 3)
        {
            return;
        }

        // 没给法线就按面法线累加，否则光照会是一片死黑
        if (mesh["normals"] is JsonArray normalArray && normalArray.Count == vertices.Count)
        {
            for (var i = 0; i < vertices.Count; i++)
            {
                if (normalArray[i] is JsonArray n && n.Count >= 3)
                {
                    var x = (float)(ValueParsers.AsDouble(n[0]) ?? 0);
                    var y = (float)(ValueParsers.AsDouble(n[1]) ?? 0);
                    var z = (float)(ValueParsers.AsDouble(n[2]) ?? 0);
                    vertices[i] = new Vertex(vertices[i].X, vertices[i].Y, vertices[i].Z, x, y, z, vertices[i].U, vertices[i].V);
                }
            }
        }
        else
        {
            ComputeNormals(vertices, indices);
        }

        // 兼容旧版 mesh.color
        if (ValueParsers.AsColor(mesh["color"]) is { } color)
        {
            device.BaseColor = new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, device.BaseColor.W);
        }

        // mesh 里也可以直接带材质（单一来源时更方便）
        if (mesh["material"] is JsonObject inlineMaterial)
        {
            ApplyMaterial(device, inlineMaterial);
        }

        device.VertexBuffer?.Dispose();
        device.IndexBuffer?.Dispose();

        device.VertexBuffer = device.D3D.CreateBuffer(vertices.ToArray(), BindFlags.VertexBuffer);
        device.IndexBuffer = device.D3D.CreateBuffer(indices.ToArray(), BindFlags.IndexBuffer);
        device.IndexCount = indices.Count;
    }

    private static void ApplyPendingMaterial(SwapChainPanel panel, Device device)
    {
        if (!Materials.Remove(panel, out var material))
        {
            return;
        }

        ApplyMaterial(device, material);
    }

    private static void ApplyMaterial(Device device, JsonObject material)
    {
        if (material["color"] is { } colorNode && ValueParsers.AsColor(colorNode) is { } color)
        {
            device.BaseColor = new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, device.BaseColor.W);
        }

        if (ValueParsers.AsDouble(material["opacity"]) is { } opacity)
        {
            device.BaseColor = new Vector4(device.BaseColor.X, device.BaseColor.Y, device.BaseColor.Z,
                Math.Clamp((float)opacity, 0f, 1f));
        }

        if (ValueParsers.AsInt(material["shading"]) is { } shading)
        {
            device.ShadeMode = Math.Clamp(shading, ShadeLambert, ShadeNormals);
        }

        if (material["shading"] is JsonValue shadingName && shadingName.TryGetValue<string>(out var modeName))
        {
            device.ShadeMode = modeName.ToLowerInvariant() switch
            {
                "phong" => ShadePhong,
                "unlit" => ShadeUnlit,
                "normals" or "normal" => ShadeNormals,
                _ => ShadeLambert,
            };
        }

        if (ValueParsers.AsDouble(material["shininess"]) is { } shininess)
        {
            device.Shininess = Math.Clamp((float)shininess, 1f, 512f);
        }

        if (ValueParsers.AsDouble(material["ambient"]) is { } ambient)
        {
            var a = Math.Clamp((float)ambient, 0f, 1f);
            device.AmbientColor = new Vector4(a, a, a, 0f);
        }

        if (ValueParsers.AsColor(material["ambientColor"]) is { } ambientColor)
        {
            device.AmbientColor = new Vector4(
                ambientColor.R / 255f, ambientColor.G / 255f, ambientColor.B / 255f, 0f);
        }

        if (ValueParsers.AsColor(material["specularColor"]) is { } specColor)
        {
            device.SpecularColor = new Vector4(
                specColor.R / 255f, specColor.G / 255f, specColor.B / 255f, device.SpecularColor.W);
        }

        if (ValueParsers.AsDouble(material["specular"]) is { } specular)
        {
            device.SpecularColor = new Vector4(device.SpecularColor.X, device.SpecularColor.Y,
                device.SpecularColor.Z, Math.Clamp((float)specular, 0f, 1f));
        }

        if (material["light"] is JsonObject light)
        {
            if (light["direction"] is JsonArray dir && dir.Count >= 3)
            {
                device.LightDirection = new Vector4(
                    (float)(ValueParsers.AsDouble(dir[0]) ?? 0.4),
                    (float)(ValueParsers.AsDouble(dir[1]) ?? -0.7),
                    (float)(ValueParsers.AsDouble(dir[2]) ?? -0.6), 0f);
            }

            if (ValueParsers.AsDouble(light["intensity"]) is { } intensity)
            {
                device.LightColor = new Vector4(device.LightColor.X, device.LightColor.Y,
                    device.LightColor.Z, Math.Clamp((float)intensity, 0f, 4f));
            }

            if (ValueParsers.AsColor(light["color"]) is { } lightColor)
            {
                device.LightColor = new Vector4(
                    lightColor.R / 255f, lightColor.G / 255f, lightColor.B / 255f, device.LightColor.W);
            }

            if (light["point"] is JsonObject pointLight)
            {
                var px = (float)(ValueParsers.AsDouble(pointLight["x"]) ?? 0);
                var py = (float)(ValueParsers.AsDouble(pointLight["y"]) ?? 0);
                var pz = (float)(ValueParsers.AsDouble(pointLight["z"]) ?? 0);
                var radius = (float)(ValueParsers.AsDouble(pointLight["radius"]) ?? 0);
                device.PointLightPos = new Vector4(px, py, pz, Math.Max(0f, radius));
                var pointIntensity = (float)(ValueParsers.AsDouble(pointLight["intensity"]) ?? 1f);
                if (ValueParsers.AsColor(pointLight["color"]) is { } pointColor)
                {
                    device.PointLightColor = new Vector4(pointColor.R / 255f, pointColor.G / 255f,
                        pointColor.B / 255f, Math.Clamp(pointIntensity, 0f, 4f));
                }
                else
                {
                    device.PointLightColor = new Vector4(1f, 1f, 1f, Math.Clamp(pointIntensity, 0f, 4f));
                }
            }
            else if (light.ContainsKey("point"))
            {
                device.PointLightPos = new Vector4(0f, 0f, 0f, 0f);
            }
        }

        if (ValueParsers.AsDouble(material["textureScaleU"]) is { } su)
        {
            device.TexScaleU = (float)su;
        }

        if (ValueParsers.AsDouble(material["textureScaleV"]) is { } sv)
        {
            device.TexScaleV = (float)sv;
        }

        if (ValueParsers.AsColor(material["skyColor"]) is { } skyColor)
        {
            device.Environment = new Vector4(skyColor.R / 255f, skyColor.G / 255f, skyColor.B / 255f, device.Environment.W);
        }

        if (ValueParsers.AsDouble(material["skyIntensity"]) is { } skyIntensity)
        {
            device.Environment = new Vector4(device.Environment.X, device.Environment.Y,
                device.Environment.Z, Math.Clamp((float)skyIntensity, 0f, 2f));
        }

        if (ValueParsers.AsColor(material["groundColor"]) is { } groundColor)
        {
            device.GroundRim = new Vector4(groundColor.R / 255f, groundColor.G / 255f,
                groundColor.B / 255f, device.GroundRim.W);
        }

        if (ValueParsers.AsDouble(material["rim"]) is { } rim)
        {
            device.GroundRim = new Vector4(device.GroundRim.X, device.GroundRim.Y,
                device.GroundRim.Z, Math.Clamp((float)rim, 0f, 2f));
        }

        if (ValueParsers.AsBool(material["flat"]) is { } flat)
        {
            device.FlatShading = flat;
        }

        if (ValueParsers.AsBool(material["wireframe"]) is { } wireframe)
        {
            device.Wireframe = wireframe;
        }

        if (material["cull"] is JsonValue cullValue && cullValue.TryGetValue<string>(out var cullName))
        {
            device.Cull = cullName.ToLowerInvariant() switch
            {
                "none" or "off" => CullMode.None,
                "front" => CullMode.Front,
                _ => CullMode.Back,
            };
        }

        if (ValueParsers.AsColor(material["background"]) is { } background)
        {
            device.ClearColor = new Color4(background.R / 255f, background.G / 255f, background.B / 255f, 1f);
        }

        if (material["texture"] is JsonObject texture)
        {
            UploadTexture(device, texture);
        }
        else if (material["texture"] is JsonValue textureValue && textureValue.TryGetValue<string>(out var none) &&
                 none.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            device.TextureView?.Dispose();
            device.Texture?.Dispose();
            device.TextureView = null;
            device.Texture = null;
            device.HasTexture = false;
        }
    }

    /// <summary>纹理数据：{"width":w,"height":h,"data":[B,G,R,A,...]}，像素自左下角逐行。</summary>
    private static void UploadTexture(Device device, JsonObject texture)
    {
        if (texture["width"] is not JsonValue wValue ||
            texture["height"] is not JsonValue hValue ||
            texture["data"] is not JsonArray data)
        {
            HostLog.Write("Viewport3D.UploadTexture: 纹理需要 width / height / data");
            return;
        }

        if (!wValue.TryGetValue<int>(out var width) || !hValue.TryGetValue<int>(out var height) ||
            width <= 0 || height <= 0 || width > 4096 || height > 4096)
        {
            HostLog.Write("Viewport3D.UploadTexture: 纹理尺寸非法");
            return;
        }

        var expected = (long)width * height * 4;
        if (data.Count != expected)
        {
            HostLog.Write($"Viewport3D.UploadTexture: 数据长度 {data.Count}，期望 {expected}");
            return;
        }

        var pixels = new byte[data.Count];
        for (var i = 0; i < data.Count; i++)
        {
            pixels[i] = (byte)Math.Clamp(ValueParsers.AsInt(data[i]) ?? 0, 0, 255);
        }

        var texture2D = device.D3D.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
        });

        // D3D11 纹理内存是从底行开始，Python 侧按顶行传入，这里逐行反转
        var rowBytes = width * 4;
        var flipped = new byte[pixels.Length];
        for (var y = 0; y < height; y++)
        {
            Array.Copy(pixels, y * rowBytes, flipped, (height - 1 - y) * rowBytes, rowBytes);
        }

        device.Context.UpdateSubresource(flipped, texture2D, 0, (uint)rowBytes, 0, null);

        var view = device.D3D.CreateShaderResourceView(texture2D);

        device.TextureView?.Dispose();
        device.Texture?.Dispose();
        device.Texture = texture2D;
        device.TextureView = view;
        device.HasTexture = true;
    }

    private static void ComputeNormals(List<Vertex> vertices, List<uint> indices)
    {
        var normals = new Vector3[vertices.Count];

        for (var i = 0; i + 2 < indices.Count; i += 3)
        {
            var i0 = (int)indices[i];
            var i1 = (int)indices[i + 1];
            var i2 = (int)indices[i + 2];

            if (i0 >= vertices.Count || i1 >= vertices.Count || i2 >= vertices.Count)
            {
                continue;
            }

            var p0 = new Vector3(vertices[i0].X, vertices[i0].Y, vertices[i0].Z);
            var p1 = new Vector3(vertices[i1].X, vertices[i1].Y, vertices[i1].Z);
            var p2 = new Vector3(vertices[i2].X, vertices[i2].Y, vertices[i2].Z);

            var normal = Vector3.Cross(p1 - p0, p2 - p0);
            normals[i0] += normal;
            normals[i1] += normal;
            normals[i2] += normal;
        }

        for (var i = 0; i < vertices.Count; i++)
        {
            var n = normals[i].LengthSquared() > 1e-8f ? Vector3.Normalize(normals[i]) : Vector3.UnitY;
            vertices[i] = new Vertex(vertices[i].X, vertices[i].Y, vertices[i].Z, n.X, n.Y, n.Z, vertices[i].U, vertices[i].V);
        }
    }

    private static void Render(SwapChainPanel panel, Device device)
    {
        var context = device.Context;

        context.OMSetRenderTargets(device.RenderTarget!, device.DepthView!);
        context.RSSetViewport(new Viewport(0, 0, device.Width, device.Height));

        context.ClearRenderTargetView(device.RenderTarget!, device.ClearColor);
        context.ClearDepthStencilView(device.DepthView!, DepthStencilClearFlags.Depth, 1f, 0);

        if (device.VertexBuffer is null || device.IndexBuffer is null || device.IndexCount == 0)
        {
            ResolveAndPresent(device);
            return;
        }

        // 相机与自转：都在宿主里按帧时间推进，不经过 Python
        var now = Environment.TickCount64;
        var dt = device.LastTick == 0 ? 0 : (now - device.LastTick) / 1000.0;
        device.LastTick = now;

        var camera = Cameras.TryGetValue(panel, out var cam) ? cam : null;
        var yaw = ValueParsers.AsDouble(camera?["yaw"]) ?? 0;
        var pitch = ValueParsers.AsDouble(camera?["pitch"]) ?? 20;
        var distance = ValueParsers.AsDouble(camera?["distance"]) ?? 3.2;
        var autoRotate = ValueParsers.AsDouble(camera?["autoRotate"]) ?? 0;
        var fov = (float)(ValueParsers.AsDouble(camera?["fov"]) ?? 45.0);

        device.Spin = (device.Spin + autoRotate * dt) % 360;

        var totalYaw = (yaw + device.Spin) * Math.PI / 180.0;
        var pitchRad = Math.Max(-89.0, Math.Min(89.0, pitch)) * Math.PI / 180.0;

        var cy = MathF.Cos((float)pitchRad);
        var eye = new Vector3(
            (float)(distance * cy * Math.Sin(totalYaw)),
            (float)(distance * Math.Sin(pitchRad)),
            (float)(distance * cy * Math.Cos(totalYaw)));

        var aspect = device.Width / (float)device.Height;
        var view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(
            Math.Clamp(fov, 10f, 120f) * MathF.PI / 180f, aspect, 0.1f, 100f);

        var world = Matrix4x4.Identity;
        var wvp = world * view * projection;

        var constants = new Constants
        {
            // HLSL 用行向量 × 矩阵，System.Numerics 是行主序，传转置即可对齐
            WorldViewProj = Matrix4x4.Transpose(wvp),
            World = Matrix4x4.Transpose(world),
            LightDirection = device.LightDirection with { W = device.Shininess },
            BaseColor = device.BaseColor,
            LightColor = device.LightColor,
            AmbientColor = device.AmbientColor,
            SpecularColor = device.SpecularColor,
            PointLightPos = device.PointLightPos,
            PointLightColor = device.PointLightColor,
            EyePosition = new Vector4(eye, device.FlatShading ? 1f : 0f),
            Environment = device.Environment,
            GroundRim = device.GroundRim,
            Params = new Vector4(device.ShadeMode, device.HasTexture ? 1f : 0f, device.TexScaleU, device.TexScaleV),
        };

        context.UpdateSubresource(constants, device.ConstantBuffer!);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.IASetInputLayout(device.InputLayout);
        context.IASetVertexBuffer(0, device.VertexBuffer, (uint)Unsafe.SizeOf<Vertex>());
        context.IASetIndexBuffer(device.IndexBuffer, Format.R32_UInt, 0);
        context.VSSetShader(device.VertexShader);
        context.VSSetConstantBuffer(0, device.ConstantBuffer);
        context.PSSetShader(device.PixelShader);
        context.PSSetConstantBuffer(0, device.ConstantBuffer);

        // CCW 为正面（FrontCounterClockwise=true），剔除背面；
        // 不设会用 D3D 默认的 CW 为正面，导致只看到几何体内表面（往里凹）。
        context.RSSetState(device.Wireframe
            ? (device.Cull == CullMode.None ? device.WireNoCullState : device.WireState)
            : (device.Cull == CullMode.None ? device.SolidNoCullState : device.SolidState));

        if (device.HasTexture && device.TextureView is not null)
        {
            context.PSSetShaderResource(0, device.TextureView);
        }

        if (device.Sampler is not null)
        {
            context.PSSetSampler(0, device.Sampler);
        }

        context.DrawIndexed((uint)device.IndexCount, 0, 0);

        ResolveAndPresent(device);
    }
}
