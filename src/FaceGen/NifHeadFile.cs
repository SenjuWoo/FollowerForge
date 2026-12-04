using nifly;

namespace FollowerForge.FaceGen;

/// <summary>
/// Thin, disposable wrapper over NiflySharp's <see cref="NifFile"/> for FaceGen head meshes.
/// Loads non-destructively (nifly round-trips blocks it does not understand) and exposes the
/// shape/texture operations the dirty-swap needs.
/// </summary>
public sealed class NifHeadFile : IDisposable
{
    private readonly NifFile _nif = new();
    private bool _loaded;

    /// <summary>
    /// BSShaderTextureSet slot 0, the skin diffuse. The face tint is slot 6
    /// (the 7th line in NifSkope). Slot 7 is the specular map.
    /// </summary>
    public const uint DiffuseSlot = 0;

    public void Load(string path)
    {
        var rc = _nif.Load(path);
        if (rc != 0) throw new InvalidDataException($"NiflySharp could not load NIF (code {rc}): {path}");
        _loaded = true;
    }

    private void EnsureLoaded()
    {
        if (!_loaded) throw new InvalidOperationException("NIF not loaded");
    }

    public IReadOnlyList<NiShape> Shapes()
    {
        EnsureLoaded();
        var result = new List<NiShape>();
        using var vec = _nif.GetShapes();
        foreach (var s in vec) result.Add(s);
        return result;
    }

    public string ShapeName(NiShape shape) => shape.name?.get() ?? "";

    public string BlockType(NiShape shape) => shape.GetBlockName();

    public ushort VertexCount(NiShape shape) => shape.GetNumVertices();

    /// <summary>BSShaderTextureSet has up to 9 slots (0 diffuse … 8).</summary>
    public const uint SlotCount = 9;

    public string GetSlot(NiShape shape, uint slot) => _nif.GetTexturePathByIndex(shape, slot) ?? "";

    public string GetDiffuse(NiShape shape) => GetSlot(shape, DiffuseSlot);

    public void SetSlot(NiShape shape, uint slot, string path)
    {
        // nifly's SetTextureSlot is a no-op when the texture list is shorter than the slot.
        // A RaceMenu head that only stored six paths never keeps a tint written at slot 6,
        // and the build then reports FACEGEN_TINT_NOT_SET. resize keeps every path already
        // present, so a specular map in slot 7 is left alone.
        var shader = _nif.GetShader(shape);
        if (shader != null && shader.HasTextureSet())
        {
            if (_nif.GetHeader().GetBlockById(shader.TextureSetRef().index) is BSShaderTextureSet set)
            {
                // SSE heads carry nine texture slots. Growing only to the tint index leaves a
                // 7-long set, which is not a Skyrim SE head. New entries are empty, so a specular
                // path already stored in slot 7 stays put.
                var need = Math.Max(slot + 1, SlotCount);
                if (set.textures.size() < need)
                    set.textures.resize(need);
            }
        }
        _nif.SetTextureSlot(shape, path, slot);
    }

    /// <summary>Every (shape, slot, path) with a non-empty texture reference.</summary>
    public IReadOnlyList<(NiShape Shape, uint Slot, string Path)> AllSlots()
    {
        EnsureLoaded();
        var result = new List<(NiShape, uint, string)>();
        foreach (var shape in Shapes())
        {
            for (uint slot = 0; slot < SlotCount; slot++)
            {
                var p = _nif.GetTexturePathByIndex(shape, slot);
                if (!string.IsNullOrWhiteSpace(p)) result.Add((shape, slot, p.Replace('/', '\\')));
            }
        }
        return result;
    }

    /// <summary>
    /// Vertex positions for a shape. Used to prove the save round-trip does not disturb the
    /// geometry — a high-poly sculpt is exactly the thing a lossy rewrite would quietly soften.
    /// </summary>
    public IReadOnlyList<(float X, float Y, float Z)> Vertices(NiShape shape)
    {
        EnsureLoaded();
        using var verts = new vectorVector3();
        _nif.GetVertsForShape(shape, verts);
        // The Vector3 wrappers are views into the native vector and die with it, so the
        // components have to be copied out before this scope ends.
        return [.. verts.Select(v => (v.x, v.y, v.z))];
    }

    /// <summary>Distinct texture paths across all shapes/slots for resolution checking.</summary>
    public IReadOnlyList<string> AllTexturePaths() =>
        AllSlots().Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ---------------------------------------------------------------- nodes

    /// <summary>A NiNode by block id and name, copied out of the native vector.</summary>
    public readonly record struct NodeInfo(uint Id, string Name);

    /// <summary>Every NiNode except the root, in block order.</summary>
    public IReadOnlyList<NodeInfo> Nodes()
    {
        EnsureLoaded();
        var header = _nif.GetHeader();
        var root = _nif.GetRootNode();
        var rootId = root is null ? uint.MaxValue : header.GetBlockID(root);
        var result = new List<NodeInfo>();
        using var nodes = _nif.GetNodes();
        foreach (var node in nodes)
        {
            var id = header.GetBlockID(node);
            if (id == rootId) continue;
            result.Add(new NodeInfo(id, node.name?.get() ?? ""));
        }
        return result;
    }

    public string RootName()
    {
        EnsureLoaded();
        return _nif.GetRootNode()?.name?.get() ?? "";
    }

    /// <summary>Renames a node through the header string table, which every bone list resolves through.</summary>
    public void RenameNode(uint blockId, string newName) => _nif.SetNodeName(blockId, newName);

    public bool HasNode(string name) => _nif.FindBlockByNameNiNode(name) is not null;

    /// <summary>Parent node name, or null when the node is missing or hangs off the root.</summary>
    public string? ParentName(string nodeName)
    {
        var node = _nif.FindBlockByNameNiNode(nodeName);
        if (node is null) return null;
        var parent = _nif.GetParentNode(node);
        var root = _nif.GetRootNode();
        if (parent is null || root is null) return null;
        var header = _nif.GetHeader();
        return header.GetBlockID(parent) == header.GetBlockID(root) ? null : parent.name?.get();
    }

    // nifly's Matrix3 exposes no element access, so transforms are carried as MatTransform objects.
    // Each one owns its own native copy, which is what lets a transform read from one file be
    // written into another.

    /// <summary>A node's transform relative to its parent.</summary>
    public MatTransform TransformToParent(string nodeName)
    {
        var t = new MatTransform();
        _nif.GetNodeTransformToParent(nodeName, t);
        return t;
    }

    /// <summary>A node's transform relative to the file's root.</summary>
    public MatTransform TransformToRoot(string nodeName)
    {
        var t = new MatTransform();
        _nif.GetNodeTransformToGlobal(nodeName, t);
        return t;
    }

    public void SetTransformToParent(string nodeName, MatTransform transform) =>
        _nif.SetNodeTransformToParent(nodeName, transform);

    /// <summary>Moves a node under another node, or under the root when <paramref name="parentName"/> is null.</summary>
    public void SetParent(string nodeName, string? parentName)
    {
        var node = _nif.FindBlockByNameNiNode(nodeName) ?? throw new InvalidOperationException($"No node '{nodeName}'");
        var parent = parentName is null ? _nif.GetRootNode() : _nif.FindBlockByNameNiNode(parentName);
        if (parent is null) throw new InvalidOperationException($"No parent node '{parentName}'");
        _nif.SetParentNode(node, parent);
    }

    /// <summary>Adds an empty node under <paramref name="parentName"/> (the root when null).</summary>
    public void AddNode(string name, MatTransform transform, string? parentName)
    {
        var parent = parentName is null ? _nif.GetRootNode() : _nif.FindBlockByNameNiNode(parentName);
        _nif.AddNode(name, transform, parent);
    }

    /// <summary>Bones a skinned shape is bound to, by name.</summary>
    public IReadOnlyList<string> BoneNames(NiShape shape)
    {
        using var bones = new vectorstring();
        _nif.GetShapeBoneList(shape, bones);
        return [.. bones];
    }

    // ---------------------------------------------------------------- string extra data

    /// <summary>Every NiStringExtraData with this name anywhere in the file: (owner is irrelevant here) value.</summary>
    public IReadOnlyList<string> StringExtraData(string name)
    {
        EnsureLoaded();
        var header = _nif.GetHeader();
        var result = new List<string>();
        for (uint i = 0; i < header.GetNumBlocks(); i++)
            if (header.GetBlockById(i) is NiStringExtraData data && data.name?.get() == name)
                result.Add(data.stringData?.get() ?? "");
        return result;
    }

    /// <summary>NiStringExtraData of this name attached directly to the root node.</summary>
    public IReadOnlyList<string> RootStringExtraData(string name)
    {
        EnsureLoaded();
        var root = _nif.GetRootNode();
        if (root is null) return [];
        var header = _nif.GetHeader();
        var result = new List<string>();
        using var indices = new vectoruint32();
        root.extraDataRefs.GetIndices(indices);
        foreach (var index in indices)
            if (header.GetBlockById(index) is NiStringExtraData data && data.name?.get() == name)
                result.Add(data.stringData?.get() ?? "");
        return result;
    }

    public void AddRootStringExtraData(string name, string value)
    {
        var root = _nif.GetRootNode() ?? throw new InvalidOperationException("NIF has no root node");
        _nif.AddStringExtraDataToNode((int)_nif.GetHeader().GetBlockID(root), name, value);
    }

    // ---------------------------------------------------------------- hair tint

    /// <summary>BSLightingShaderProperty shader type 6, "Hair Tint".</summary>
    public const uint HairTintShaderType = 6;

    /// <summary>
    /// The shape's lighting shader. NifFile.GetShader hands back a plain NiShader wrapper that never
    /// matches the derived type, so the block is fetched through the header, which returns it typed.
    /// </summary>
    private BSLightingShaderProperty? LightingShader(NiShape shape)
    {
        using var shaderRef = shape.ShaderPropertyRef();
        return shaderRef.IsEmpty() ? null : _nif.GetHeader().GetBlockById(shaderRef.index) as BSLightingShaderProperty;
    }

    public bool IsHairTint(NiShape shape) =>
        LightingShader(shape) is { } shader && shader.GetShaderType() == HairTintShaderType;

    public (float R, float G, float B)? HairTint(NiShape shape)
    {
        if (LightingShader(shape) is not { } shader || shader.GetShaderType() != HairTintShaderType)
            return null;
        var c = shader.hairTintColor;
        return (c.x, c.y, c.z);
    }

    /// <summary>Writes the "Hair Tint Color" the Creation Kit bakes from the NPC's hair colour form.</summary>
    public bool SetHairTint(NiShape shape, float r, float g, float b)
    {
        if (LightingShader(shape) is not { } shader || shader.GetShaderType() != HairTintShaderType)
            return false;
        shader.hairTintColor = new Vector3 { x = r, y = g, z = b };
        return true;
    }

    /// <summary>Non-destructive save: no optimization, no block reordering — unknown blocks preserved.</summary>
    public void Save(string path)
    {
        EnsureLoaded();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var options = new NifSaveOptions { optimize = false, sortBlocks = false };
        var rc = _nif.Save(path, options);
        if (rc != 0) throw new IOException($"NiflySharp could not save NIF (code {rc}): {path}");
    }

    public void Dispose() => _nif.Dispose();
}
