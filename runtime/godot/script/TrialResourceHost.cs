// SPDX-License-Identifier: MIT
// Independently authored direct-resource experiment. No game payload is embedded.
using Godot;
using System;
using System.IO;
using System.Text.Json;

public partial class TrialResourceHost : Node
{
    private TrialResourceLoader loader;
    public override void _EnterTree()
    {
        try
        {
            TrialAssets.Initialize();
            loader = new TrialResourceLoader();
            ResourceLoader.AddResourceFormatLoader(loader, true);
        }
        catch (Exception ex)
        {
            GD.PushError("Direct-resource initialization failed: " + ex);
            GetTree().Quit(72);
        }
    }
    public override void _Ready()
    {
        if (loader == null) return;
        Callable.From(() => {
            var error = GetTree().ChangeSceneToFile("res://main.tscn");
            if (error != Error.Ok) { GD.PushError("Direct main scene: " + error); GetTree().Quit(74); }
        }).CallDeferred();
    }
    public override void _ExitTree()
    {
        if (loader == null) return;
        ResourceLoader.RemoveResourceFormatLoader(loader);
        loader.Dispose();
        loader = null;
    }
}
