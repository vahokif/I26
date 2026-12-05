{
  description = "Interstate '76 reimplemented on Godot 4 (C#), reading the original install at runtime";

  # unstable for Godot 4.7's .NET build; 25.05 carries 4.4.
  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = { self, nixpkgs }:
    let
      system = "x86_64-linux";
      pkgs = import nixpkgs {
        inherit system;
        # steam-run (testing the release builds in a plain FHS environment) is the only unfree package here
        config.allowUnfreePredicate = p: builtins.elem (nixpkgs.lib.getName p) [ "steam-run" "steam-unwrapped" "steam" ];
      };
      # crossgen2, which compiles the exports' assemblies ahead (ReadyToRun, tools/release.sh): nixpkgs' source-built
      # Microsoft.NETCore.App.Crossgen2.linux-x64 (the SDK's .NET version, all its target JITs: win/linux/osx, x64/arm64/arm),
      # linked against nix's glibc, so it runs on NixOS and on any Linux with Nix; the one NuGet ships is a generic Linux
      # binary (/lib64/ld-linux) that NixOS cannot run. In the NixOS binary cache: nothing to build.
      crossgen2 = pkgs.lib.findFirst (p: (p.pname or "") == "Microsoft.NETCore.App.Crossgen2.linux-x64")
        (throw "no Crossgen2 package in dotnetCorePackages.sdk_8_0.packages") pkgs.dotnetCorePackages.sdk_8_0.packages;
    in {
      # The mono export templates of the same Godot as the devShell's editor (tools/release.sh exports with them).
      packages.${system}.export-templates = pkgs.godotPackages.export-templates-mono-bin;
      devShells.${system} = rec {
        # the tools tools/release.sh needs and no more (it runs its steps in this shell; the GitHub builds enter it too):
        # everything here comes from the NixOS binary cache, so a fresh machine downloads it and builds nothing
        release = pkgs.mkShell {
          packages = [
            pkgs.dotnet-sdk_8
            pkgs.godot_4-mono
            pkgs.python3
            pkgs.git
            # signs the macOS bundle again (tools/release.sh): Godot's own signer writes entitlements macOS rejects
            pkgs.rcodesign
          ];
          shellHook = ''
            export DOTNET_CLI_TELEMETRY_OPTOUT=1
            export DOTNET_NOLOGO=1
            export DOTNET_ROOT=${pkgs.dotnet-sdk_8}/share/dotnet
            # the crossgen2 an export with I26ReadyToRun=true runs instead of the NuGet one (game/I76.Game.csproj, Directory.Build.targets)
            export I26Crossgen2Dir=${crossgen2}/share/nuget/packages/microsoft.netcore.app.crossgen2.linux-x64/${crossgen2.version}/tools
          '';
        };
        default = pkgs.mkShell {
          inputsFrom = [ release ];
          packages = [
            pkgs.jq
            # tools/shot.sh renders on the GPU in a private headless Weston
            pkgs.weston
            pkgs.unzip
            # the comparison sheets (contact sheets)
            pkgs.imagemagick
            # runs an unpacked release zip as a player's machine would (tools/release.sh's output)
            pkgs.steam-run
          ];
          inherit (release) shellHook;
        };
      };
    };
}
