using Keen.VRage.Library.Mathematics;

namespace SE2RemoteCameraActionTraffic;

/// <summary>An asteroid as a sphere: its real size once measured, until then the box it is stored in.</summary>
internal readonly record struct AsteroidInfo(string Key, Vector3D Center, double Radius, bool Measured = false);
