// SPDX-License-Identifier: MIT
using Godot;

public partial class NativePlayerSession : Node
{
    public PlayerProfile Profile;
    public void FlushProfile() => NativePlayerMode.FlushProfile();
    public override void _ExitTree() { Profile?.Dispose(); Profile = null; }
}
