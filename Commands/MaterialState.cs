using V12.Components;

namespace V12.Basic.Commands;

/// <summary>
/// A serializable snapshot of a <see cref="MaterialComponent"/>. The command and
/// the wire payload both use this so undo restores the whole surface.
/// </summary>
public sealed class MaterialState
{
    public float R { get; set; } = 1f;
    public float G { get; set; } = 1f;
    public float B { get; set; } = 1f;
    public float A { get; set; } = 1f;
    public float Metallic { get; set; }
    public float Roughness { get; set; } = 0.5f;
    public float EmissionR { get; set; }
    public float EmissionG { get; set; }
    public float EmissionB { get; set; }
    public float EmissionEnergy { get; set; } = 1f;
    public float NormalScale { get; set; } = 1f;
    public float AlphaCutoff { get; set; } = 0.5f;
    public bool DoubleSided { get; set; }
    public bool Triplanar { get; set; }
    public bool TriplanarWorld { get; set; }
    public float TriplanarSharpness { get; set; } = 1f;
    public int UvSet { get; set; }
    public bool Unlit { get; set; }
    public bool NoDepthTest { get; set; }
    public string? ShaderUri { get; set; }
    public string? MaterialName { get; set; }
    public string? TextureUrl { get; set; }
    public string? AlbedoTexture { get; set; }
    public string? NormalTexture { get; set; }
    public string? MetallicTexture { get; set; }
    public string? RoughnessTexture { get; set; }
    public string? EmissionTexture { get; set; }
    public string? OcclusionTexture { get; set; }
    public float Uv1OffsetX { get; set; }
    public float Uv1OffsetY { get; set; }
    public float Uv1ScaleX { get; set; } = 1f;
    public float Uv1ScaleY { get; set; } = 1f;

    public static MaterialState Capture(MaterialComponent material)
    {
        return new MaterialState
        {
            R = material.R,
            G = material.G,
            B = material.B,
            A = material.A,
            Metallic = material.Metallic,
            Roughness = material.Roughness,
            EmissionR = material.EmissionR,
            EmissionG = material.EmissionG,
            EmissionB = material.EmissionB,
            EmissionEnergy = material.EmissionEnergy,
            NormalScale = material.NormalScale,
            AlphaCutoff = material.AlphaCutoff,
            DoubleSided = material.DoubleSided,
            Triplanar = material.Triplanar,
            TriplanarWorld = material.TriplanarWorld,
            TriplanarSharpness = material.TriplanarSharpness,
            UvSet = material.UvSet,
            Unlit = material.Unlit,
            NoDepthTest = material.NoDepthTest,
            ShaderUri = material.ShaderUri,
            MaterialName = material.MaterialName,
            TextureUrl = material.TextureUrl,
            AlbedoTexture = material.AlbedoTexture,
            NormalTexture = material.NormalTexture,
            MetallicTexture = material.MetallicTexture,
            RoughnessTexture = material.RoughnessTexture,
            EmissionTexture = material.EmissionTexture,
            OcclusionTexture = material.OcclusionTexture,
            Uv1OffsetX = material.Uv1OffsetX,
            Uv1OffsetY = material.Uv1OffsetY,
            Uv1ScaleX = material.Uv1ScaleX,
            Uv1ScaleY = material.Uv1ScaleY,
        };
    }

    public MaterialState Copy()
    {
        return new MaterialState
        {
            R = R,
            G = G,
            B = B,
            A = A,
            Metallic = Metallic,
            Roughness = Roughness,
            EmissionR = EmissionR,
            EmissionG = EmissionG,
            EmissionB = EmissionB,
            EmissionEnergy = EmissionEnergy,
            NormalScale = NormalScale,
            AlphaCutoff = AlphaCutoff,
            DoubleSided = DoubleSided,
            Triplanar = Triplanar,
            TriplanarWorld = TriplanarWorld,
            TriplanarSharpness = TriplanarSharpness,
            UvSet = UvSet,
            Unlit = Unlit,
            NoDepthTest = NoDepthTest,
            ShaderUri = ShaderUri,
            MaterialName = MaterialName,
            TextureUrl = TextureUrl,
            AlbedoTexture = AlbedoTexture,
            NormalTexture = NormalTexture,
            MetallicTexture = MetallicTexture,
            RoughnessTexture = RoughnessTexture,
            EmissionTexture = EmissionTexture,
            OcclusionTexture = OcclusionTexture,
            Uv1OffsetX = Uv1OffsetX,
            Uv1OffsetY = Uv1OffsetY,
            Uv1ScaleX = Uv1ScaleX,
            Uv1ScaleY = Uv1ScaleY,
        };
    }

    public void Apply(MaterialComponent material)
    {
        material.R = R;
        material.G = G;
        material.B = B;
        material.A = A;
        material.Metallic = Metallic;
        material.Roughness = Roughness;
        material.EmissionR = EmissionR;
        material.EmissionG = EmissionG;
        material.EmissionB = EmissionB;
        material.EmissionEnergy = EmissionEnergy;
        material.NormalScale = NormalScale;
        material.AlphaCutoff = AlphaCutoff;
        material.DoubleSided = DoubleSided;
        material.Triplanar = Triplanar;
        material.TriplanarWorld = TriplanarWorld;
        material.TriplanarSharpness = TriplanarSharpness;
        material.UvSet = UvSet;
        material.Unlit = Unlit;
        material.NoDepthTest = NoDepthTest;
        material.ShaderUri = ShaderUri;
        material.MaterialName = MaterialName;
        material.TextureUrl = TextureUrl;
        material.AlbedoTexture = AlbedoTexture;
        material.NormalTexture = NormalTexture;
        material.MetallicTexture = MetallicTexture;
        material.RoughnessTexture = RoughnessTexture;
        material.EmissionTexture = EmissionTexture;
        material.OcclusionTexture = OcclusionTexture;
        material.Uv1OffsetX = Uv1OffsetX;
        material.Uv1OffsetY = Uv1OffsetY;
        material.Uv1ScaleX = Uv1ScaleX;
        material.Uv1ScaleY = Uv1ScaleY;
    }
}
