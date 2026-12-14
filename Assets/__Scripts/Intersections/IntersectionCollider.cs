using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
///     A custom collider that makes use of the fast <see cref="Intersections" /> algorithms.
/// </summary>
public class IntersectionCollider : MonoBehaviour
{
    // Ribbon meshes can change without replacing the Mesh object. Reuse readback lists, but keep each
    // collider's transformed vertices separate and reread the mesh when the collider refreshes.
    private static readonly List<Vector3> vertexReadback = new();
    private static readonly List<int> triangleReadback = new();

    /// <summary>
    ///     The collider mesh. A more detailed mesh results in less performance.
    /// </summary>
    [Tooltip("The collider mesh. A more detailed mesh results in less performance.")]
    public Mesh Mesh;

    public Vector3 Center = Vector3.zero;
    public Vector3 Size = Vector3.one;

    /// <summary>
    ///     A cached array of triangles from the <see cref="Mesh" />.
    /// </summary>
    [NonSerialized] public int[] MeshTriangles;

    /// <summary>
    ///     A cached array of vertices from the <see cref="Mesh" />.
    /// </summary>
    [NonSerialized] public Vector3[] MeshVertices;

    /// <summary>
    ///     Bounding box of the collider in local space.
    /// </summary>
    [NonSerialized] public Bounds CollisionBounds;

    /// <summary>
    ///     The cached layers that the collider is on.
    /// </summary>
    [NonSerialized] public int CollisionLayer;

    internal int RegisteredLayer = -1;
    internal readonly List<(int Group, int Index)> RegisteredSlots = new(1);
    private Mesh cachedMesh;
    private Vector3 cachedCenter;
    private Vector3 cachedSize;

    // A ribbon can render on an editor layer while sharing the picking layer of its event.
    [NonSerialized] public int CollisionLayerOverride = -1;

    /// <summary>
    ///     The group the collider is in
    /// </summary>
    [NonSerialized] public List<int> CollisionGroups = new List<int> { 0 };

    private void OnEnable() => RefreshMeshData(register: true, forceMeshRead: false);

    private void OnDisable() => Intersections.UnregisterColliderFromGroups(this);

    private void OnDestroy() => Intersections.UnregisterColliderFromGroups(this);

    //private void OnValidate() => RefreshMeshData();

    private void OnDrawGizmosSelected()
    {
        if (Mesh == null) return;

        var center = transform.TransformPoint(Center);

        Gizmos.color = Color.green;

        var modifiedScale = default(Vector3);
        modifiedScale.x = transform.lossyScale.x * Size.x;
        modifiedScale.y = transform.lossyScale.y * Size.y;
        modifiedScale.z = transform.lossyScale.z * Size.z;

        Gizmos.DrawWireMesh(Mesh, center, transform.rotation, modifiedScale);

        var bounds = Mesh.bounds;

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireCube(bounds.center + center, bounds.size);
    }

    /// <summary>
    ///     Unregisters the collider from the Intersections system, refreshes Mesh information, then re-registers the collider.
    /// </summary>
    public void HardRefresh()
    {
        var wasRegistered = Intersections.UnregisterColliderFromGroups(this);
        RefreshMeshData(wasRegistered, forceMeshRead: true);
    }

    // UpdateGridPosition runs multiple times per spawn and on in-place refreshes. Skip
    // unregister/register churn when the collider is already assigned solely to this chunk.
    public void SetCollisionGroup(int group)
    {
        if (CollisionGroups.Count == 1 && CollisionGroups[0] == group)
            return;

        var unregistered = Intersections.UnregisterColliderFromGroups(this);
        CollisionGroups.Clear();
        CollisionGroups.Add(group);
        if (unregistered)
            Intersections.RegisterColliderToGroups(this);
    }

    private void RefreshMeshData(bool register = true, bool forceMeshRead = false)
    {
        if (Mesh == null) return;

        CollisionLayer = CollisionLayerOverride >= 0
            ? CollisionLayerOverride
            : gameObject.layer;
        if (!forceMeshRead
            && MeshVertices != null
            && ReferenceEquals(Mesh, cachedMesh)
            && Center == cachedCenter
            && Size == cachedSize)
        {
            if (CollisionGroups == null || CollisionGroups.Count == 0) CollisionGroups = new List<int> { 0 };

            if (register) Intersections.RegisterColliderToGroups(this);
            return;
        }

        Mesh.GetVertices(vertexReadback);
        if (MeshVertices == null || MeshVertices.Length != vertexReadback.Count)
            Array.Resize(ref MeshVertices, vertexReadback.Count);

        var triangleCount = 0;
        for (var submesh = 0; submesh < Mesh.subMeshCount; submesh++)
            triangleCount += (int)Mesh.GetIndexCount(submesh);

        if (MeshTriangles == null || MeshTriangles.Length != triangleCount)
            Array.Resize(ref MeshTriangles, triangleCount);

        var triangleOffset = 0;
        for (var submesh = 0; submesh < Mesh.subMeshCount; submesh++)
        {
            Mesh.GetTriangles(triangleReadback, submesh);
            triangleReadback.CopyTo(0, MeshTriangles, triangleOffset, triangleReadback.Count);
            triangleOffset += triangleReadback.Count;
        }

        CollisionBounds = new();

        for (var i = 0; i < MeshVertices.Length; i++)
        {
            MeshVertices[i] = Vector3.Scale(vertexReadback[i] + Center, Size);

            CollisionBounds.Encapsulate(MeshVertices[i]);
        }

        cachedMesh = Mesh;
        cachedCenter = Center;
        cachedSize = Size;

        if (CollisionGroups == null || CollisionGroups.Count == 0) CollisionGroups = new List<int> { 0 };

        if (register) Intersections.RegisterColliderToGroups(this);
    }
}
