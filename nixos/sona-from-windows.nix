# sona-from-windows.nix: Sona's side of the Sona Linux Installer.
#
# The Windows program (this repository's src folder) puts the files of
# Sona's big install disc on a FAT32 partition labelled SONAWIN, writes the
# answers to its questions there, and restarts into it once. This module,
# imported by Sona's live disc (iso.nix in github:sona-linux/Sona), puts
# on the disc what the Windows program needs, and makes the disc install
# Sona by itself when it was started that way.
#
#     sona.fromWindows.enable = true;
#     sona.fromWindows.hardwareScript = ./installer/sona-hardware.py;
#
# What goes on the disc, in the folder sona-wininst:
#   bzImage, initrd   the kernel and an initrd of a second version of the
#                     same live system ("started from Windows", below)
#   systemd-bootx64.efi  the boot loader the Windows program puts on the
#                     EFI partition; it finds SONAWIN (marked as XBOOTLDR)
#                     and the entry the Windows program writes there
#   boot.json         how to start them, and how to lay out the store
#
# On a disc that is to start with Secure Boot on (sona.fromWindows.signedLoader),
# systemd-boot, which nobody signed, is not used. In its place are shim, GRUB
# and shim's key manager, as Ubuntu has them signed, and never changed:
#   shimx64.efi, grubx64.efi, mmx64.efi
#   grub.cfg          GRUB's menu: it finds SONAWIN by its label, and starts
#                     the kernel from there. If that can't be done, it goes
#                     back to the firmware, which then starts Windows
#   grub-way.cfg      leads to that menu, from the first place where Ubuntu's
#                     GRUB looks (boot/grub/x86_64-efi/grub.cfg). Without it,
#                     GRUB would take the menu of an Ubuntu stick that happens
#                     to be plugged in
# and boot.json (format 3) says where each goes on the EFI partition. The
# kernel has to be one that Canonical signed too; the disc sees to that.
#
# Started from Windows, the system is the live disc as always (the Sona
# desktop, Linda talking) with three differences:
#   1. Its store comes from SONAWIN, not from a DVD or USB stick. The
#      store (nix-store.squashfs) can be more than a FAT32 file can
#      hold (4 GB), so the Windows program splits it into parts
#      (nix-store.squashfs.000, .001, ...). The initrd joins them again
#      with the kernel's device mapper (a "linear" device: no copy, no
#      memory used) and mounts that. SONAWIN stays mounted, read-only,
#      the whole time: nothing is copied into memory, so 8 GB of memory is
#      plenty, where copying the store into memory would need 12 or more.
#   2. Calamares does not open by itself. sona-from-windows (a system
#      service, sona_fromwindows.py) installs Sona with the answers from
#      Windows instead: the newest one, as the installer on the disc does
#      (what the disc has comes from its own store, the rest from the
#      internet), and says what it does. A small window
#      (sona_fromwindows_window.py) shows the same sentences and takes
#      Escape to stop.
#   3. "sona.wininst=1" on the kernel's command line, for anything that
#      wants to know.
#
# Because SONAWIN is in use until the live system stops, it can't be
# removed at the end of the install. The installed Sona does it at its
# first start instead (a few lines that sona_fromwindows.py adds to its
# configuration.nix, which take themselves out again afterwards): SONAWIN
# goes, and Sona's partition grows into its space.

{ config, lib, pkgs, extendModules, ... }:

let
  cfg = config.sona.fromWindows;

  # The size of each part of the store on SONAWIN. Below FAT32's limit of
  # 4 GiB less one byte, and a whole number of 4 KiB blocks.
  partBytes = 2 * 1024 * 1024 * 1024;

  # The same live system, started from SONAWIN (see 1. to 3. above).
  started = extendModules {
    modules = [ { sona.fromWindows.started = true; } ];
  };
  startedConfig = started.config;

  signed = cfg.signedLoader != null;
  options = "init=${startedConfig.system.build.toplevel}/init "
    + toString startedConfig.boot.kernelParams;

  grubMenu = pkgs.runCommand "sona-from-windows-grub.cfg"
    { nativeBuildInputs = [ pkgs.grub2_efi ]; menu = ''
      # Written by nixos/sona-from-windows.nix in sona-linux-installer.
      set default=0
      # For when it can't be started: nobody reads the screen aloud here.
      set fallback=1
      set timeout=0
      terminal_input console
      terminal_output console
      search --no-floppy --set=root --label SONAWIN
      # Two beeps: Sona comes by itself.
      play 960 440 1 0 4 440 1
      menuentry "Sona installer" {
        echo "Starting Sona. This can take a few minutes."
        linux /sona-wininst/bzImage ${options}
        initrd /sona-wininst/initrd
      }
      menuentry "Back to Windows" {
        exit
      }
    ''; passAsFile = [ "menu" ]; } ''
    grub-script-check "$menuPath"
    cp "$menuPath" $out
  '';
  # (The Windows program knows the file as its own by the folder's name in it.)
  grubWay = pkgs.writeText "grub-way.cfg" ''
    # Written by the Sona Linux Installer.
    source /EFI/sona-installer/grub.cfg
  '';
  # Where each file goes on the EFI partition.
  espFiles = {
    "shimx64.efi" = "EFI/sona-installer/BOOTX64.EFI";
    "grubx64.efi" = "EFI/sona-installer/grubx64.efi";
    "mmx64.efi" = "EFI/sona-installer/mmx64.efi";
    "grub.cfg" = "EFI/sona-installer/grub.cfg";
    "grub-way.cfg" = "boot/grub/x86_64-efi/grub.cfg";
  };
  signedFiles = {
    "grub.cfg" = "${grubMenu}";
    "grub-way.cfg" = "${grubWay}";
  } // lib.genAttrs [ "shimx64.efi" "grubx64.efi" "mmx64.efi" ] (name: "${cfg.signedLoader}/${name}");
  # The same files as they lie on the EFI partition, for sona_fromwindows.py.
  signedEsp = pkgs.runCommand "sona-from-windows-esp" { } (lib.concatStrings (lib.mapAttrsToList (name: to: ''
    install -Dm644 ${signedFiles.${name}} $out/${to}
  '') espFiles));

  boot = pkgs.writeText "boot.json" (builtins.toJSON ({
    # 2: the big disc, with the store in parts (format 1 was the network
    # installer's, copied whole into memory; it is gone).
    # 3: the same, started with Ubuntu's signed shim and GRUB.
    format = if signed then 3 else 2;
    label = "SONAWIN";
    version = config.system.nixos.label;
    kernel = "/sona-wininst/bzImage";
    initrd = "/sona-wininst/initrd";
    # Sona installs from this disc without the internet.
    offline = cfg.offline;
    squashfs = "/nix-store.squashfs";
    # The Windows program writes the store as these parts, in order.
    squashfs_parts = {
      prefix = "/nix-store.squashfs.";
      digits = 3;
      bytes = partBytes;
    };
    inherit options;
  } // (if signed then {
    esp_files = lib.mapAttrsToList (name: to: { from = "/sona-wininst/${name}"; inherit to; }) espFiles;
  } else {
    loader = "/sona-wininst/systemd-bootx64.efi";
  })));

  files = {
    "bzImage" = "${startedConfig.boot.kernelPackages.kernel}/${startedConfig.system.boot.loader.kernelFile}";
    "initrd" = "${startedConfig.system.build.initialRamdisk}/${startedConfig.system.boot.loader.initrdFile}";
    "boot.json" = "${boot}";
  } // (if signed then signedFiles else { "systemd-bootx64.efi" = systemdBoot; });
  systemdBoot = "${config.systemd.package}/lib/systemd/boot/efi/systemd-bootx64.efi";

  python = pkgs.python3.withPackages (ps: [ ps.pygobject3 ]);

  # The install itself (as root) and its window (as the live user).
  programs = pkgs.stdenv.mkDerivation {
    pname = "sona-from-windows";
    version = "2";
    src = ./.;
    nativeBuildInputs = [ pkgs.gobject-introspection pkgs.wrapGAppsHook3 ];
    buildInputs = [ pkgs.gtk3 python ];
    dontWrapGApps = false;
    installPhase = ''
      install -Dm644 sona_fromwindows.py $out/share/sona-from-windows/sona_fromwindows.py
      install -Dm755 sona_fromwindows_window.py $out/bin/sona-from-windows-window
      substituteInPlace $out/bin/sona-from-windows-window \
        --replace-fail "#!/usr/bin/env python3" "#!${python}/bin/python3"
    '';
  };

  # The tools the install uses. Everything else (nixos-install, nix)
  # comes from the live system.
  tools = with pkgs; [
    util-linux gptfdisk parted dosfstools e2fsprogs efibootmgr coreutils
    gnused gnugrep findutils kmod systemd speechd nixos-install-tools
    config.nix.package
  ];

  storeService = ''
    # The parts of the store on SONAWIN, joined into one device.
    set -eu
    iso=/sysroot/iso
    parts=$(ls "$iso"/nix-store.squashfs.[0-9][0-9][0-9] 2>/dev/null | sort || true)
    if [ -z "$parts" ]; then
      if [ -e "$iso/nix-store.squashfs" ]; then
        parts="$iso/nix-store.squashfs"
      else
        echo "SONAWIN has no Sona store on it." >&2
        exit 1
      fi
    fi
    : > /run/sona-store.table
    start=0
    for part in $parts; do
      loop=$(losetup --read-only --find --show "$part")
      sectors=$(blockdev --getsz "$loop")
      echo "$start $sectors linear $loop 0" >> /run/sona-store.table
      start=$((start + sectors))
    done
    dmsetup create sona-store --readonly --noudevsync < /run/sona-store.table
    dev=/dev/$(dmsetup info -c --noheadings -o blkdevname sona-store)
    mkdir -p /sysroot/nix/.ro-store
    mount -t squashfs -o ro "$dev" /sysroot/nix/.ro-store
  '';
in
{
  options.sona.fromWindows = {
    enable = lib.mkEnableOption "starting this live disc from Windows with the Sona Linux Installer";
    hardwareScript = lib.mkOption {
      type = lib.types.nullOr lib.types.path;
      default = null;
      description = ''
        Sona's hardware finder (installer/sona-hardware.py in Sona): the
        lines it prints go into the new computer's configuration.nix, as
        the Calamares installer does it; with --json, its sona-hardware.json.
      '';
    };
    installFiles = lib.mkOption {
      type = lib.types.str;
      default = "/run/current-system/sw/share/sona-install";
      description = "The new computer's flake.nix and flake.lock (installer.nix in Sona).";
    };
    liveUser = lib.mkOption {
      type = lib.types.str;
      default = config.services.displayManager.autoLogin.user;
      description = "The live session's user, who hears what the install says.";
    };
    offline = lib.mkOption {
      type = lib.types.bool;
      default = false;
      description = ''
        Whether everything the new computer needs is on this disc, so that
        nobody is asked for the internet.
      '';
    };
    signedLoader = lib.mkOption {
      type = lib.types.nullOr lib.types.path;
      default = null;
      description = ''
        A folder with Ubuntu's signed start files (shimx64.efi, grubx64.efi
        and mmx64.efi), for a disc that starts with Secure Boot on. The
        started system then has to have a kernel that Canonical signed.
      '';
    };
    started = lib.mkOption {
      type = lib.types.bool;
      default = false;
      internal = true;
      description = "True in the version of the system started from Windows.";
    };
  };

  config = lib.mkIf cfg.enable (lib.mkMerge [
    (lib.mkIf (!cfg.started) {
      # What the Windows program takes from the disc. The started system's
      # own parts go into the disc's store too; nearly all of it is shared
      # with this one.
      isoImage.contents = lib.mapAttrsToList (name: source: {
        inherit source;
        target = "/sona-wininst/${name}";
      }) files;
      isoImage.storeContents = [ startedConfig.system.build.toplevel ];
      # The same files by themselves: nix build .#sona-from-windows-files
      system.build.sonaFromWindows = pkgs.runCommand "sona-from-windows-files" { } ''
        mkdir -p $out/sona-wininst
        ${lib.concatStrings (lib.mapAttrsToList (name: source: ''
          cp ${source} $out/sona-wininst/${name}
        '') files)}
      '';
      system.build.sonaFromWindowsStarted = startedConfig.system.build.toplevel;
    })

    (lib.mkIf cfg.started {
      # The store from SONAWIN (1. above). The disc sets all its file
      # systems at once with a priority of its own, so they are all given
      # again here: /iso is SONAWIN, and /nix/.ro-store is mounted by the
      # service below instead.
      fileSystems = lib.mkOverride 40 (
        (builtins.removeAttrs config.lib.isoFileSystems [ "/nix/.ro-store" ]) // {
          "/iso" = {
            device = "/dev/disk/by-label/SONAWIN";
            fsType = "vfat";
            options = [ "ro" ];
            neededForBoot = true;
            noCheck = true;
          };
        });
      boot.initrd.supportedFilesystems.vfat = true;
      boot.initrd.availableKernelModules = [ "dm_mod" "vfat" "nls_cp437" "nls_iso8859_1" ];
      boot.initrd.kernelModules = [ "dm_mod" ];
      boot.initrd.systemd.services.sona-wininst-store = {
        description = "Join the parts of Sona's store on SONAWIN";
        requiredBy = [ "sysroot-nix-store.mount" ];
        before = [ "sysroot-nix-store.mount" "initrd-switch-root.target" ];
        unitConfig = {
          DefaultDependencies = false;
          RequiresMountsFor = "/sysroot/iso /sysroot";
        };
        serviceConfig = {
          Type = "oneshot";
          RemainAfterExit = true;
        };
        path = [ pkgs.coreutils config.boot.initrd.systemd.package.util-linux pkgs.lvm2.bin ];
        script = storeService;
      };
      boot.kernelParams = [ "sona.wininst=1" ];

      # 2. above: no Calamares at login; this instead. Nor Sona's welcome
      # tour or update check: a window of theirs on top would take the
      # Escape meant for this one.
      environment.extraSetup = ''
        rm -f $out/etc/xdg/autostart/calamares.desktop \
          $out/etc/xdg/autostart/sona-welcome.desktop \
          $out/etc/xdg/autostart/sona-update-check.desktop
      '';
      environment.etc."xdg/autostart/sona-welcome.desktop".enable = lib.mkForce false;
      environment.etc."xdg/autostart/sona-update-check.desktop".enable = lib.mkForce false;
      environment.systemPackages = [ programs pkgs.efibootmgr pkgs.gptfdisk ];
      environment.etc."xdg/autostart/sona-from-windows.desktop".text = ''
        [Desktop Entry]
        Type=Application
        Name=Sona is being installed from Windows
        Exec=${programs}/bin/sona-from-windows-window
        NoDisplay=true
      '';
      systemd.services.sona-from-windows = {
        description = "Install Sona with the answers from Windows";
        wantedBy = [ "multi-user.target" ];
        after = [ "display-manager.service" "local-fs.target" ];
        path = tools ++ [ "/run/current-system/sw" ];
        environment.PYTHONDONTWRITEBYTECODE = "1";
        serviceConfig = {
          Type = "simple";
          ExecStart = lib.concatStringsSep " " ([
            "${pkgs.python3}/bin/python3" "-I"
            "${programs}/share/sona-from-windows/sona_fromwindows.py"
            "--user" cfg.liveUser
            "--install-files" cfg.installFiles
            "--loader" (if signed then signedEsp else systemdBoot)
          ] ++ lib.optional cfg.offline "--offline"
            ++ lib.optionals (cfg.hardwareScript != null) [
            "--hardware" "${cfg.hardwareScript}"
          ]);
          Restart = "no";
          # When the memory runs out and Linux ends Nix, this goes on: it
          # says that the installation failed, and puts the disk back.
          OOMPolicy = "continue";
        };
      };
    })
  ]);
}
