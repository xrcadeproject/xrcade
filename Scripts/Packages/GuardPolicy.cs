using System;
using System.Collections.Generic;
using System.Linq;

namespace Xrcade.Packages;

/// <summary>What the running XRCade tells <see cref="ScriptGuard"/>, see PackageApi.</summary>
public sealed class GuardRules
{
    /// <summary>Methods, properties, signals and enums of the nodes for creators, such as "HapticPulse".</summary>
    public IReadOnlySet<string> ApiNames = new HashSet<string>();
    /// <summary>Their classes and the autoloads a package may name, such as "GameScreen".</summary>
    public IReadOnlySet<string> ApiClasses = new HashSet<string>();
    /// <summary>Scripts of XRCade a scene may use, such as "res://Scripts/Api/GameScreen.cs".</summary>
    public IReadOnlySet<string> Scripts = new HashSet<string>();
    /// <summary>Other autoloads and classes of XRCade. A package cannot give these names to something of its own.</summary>
    public IReadOnlySet<string> TakenNames = new HashSet<string>();
    /// <summary>The file a uid belongs to in XRCade, null when it has none.</summary>
    public Func<string, string> UidPath = _ => null;
    /// <summary>Unpacks one Zstandard block to the given size. Null: compressed files cannot be read and are refused.</summary>
    public Func<byte[], int, byte[]> Unpack;
}

/// <summary>What a package can do beside being looked at. The order is the one of the question to the player.</summary>
[Flags]
public enum PackageAbilities
{
    None = 0,
    Keys = 1, Serial = 2, IoBoard = 4, Touch = 8, Watch = 16, Camera = 32, CardFile = 64, Share = 128,
}

/// <summary>Which names a package may use, for <see cref="ScriptGuard"/>.</summary>
internal static class GuardPolicy
{
    private static HashSet<string> Set(string names) => new(names.Split((char[])null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    public static readonly HashSet<string> Classes = Set(GuardNames.Classes);
    public static readonly HashSet<string> OtherClasses = Set(GuardNames.OtherClasses + " GDScript GDScriptNativeClass CSharpScript GodotSharp");
    public static readonly HashSet<string> Types = Set(GuardNames.Types + " Variant");
    public static readonly HashSet<string> Members = Set(GuardNames.Members + " new free create_timer process_frame physics_frame get_frame");
    public static readonly HashSet<string> Constants = Set(GuardNames.Constants + " PI TAU INF NAN");
    public static readonly HashSet<string> Enums = Set(GuardNames.Enums);
    public static readonly HashSet<string> Functions = Set(GuardNames.Functions
        + " len range char ord convert type_exists is_instance_of Color8 assert print_debug print_stack get_stack load preload");

    /// <summary>
    /// Harmful although the class they belong to is fine: they reach scripts, files, the whole program or text that
    /// becomes code. Refused as a name in code and as a text that names a member.
    /// </summary>
    public static readonly HashSet<string> Denied = Set("""
        get_script set_script script source_code get_source_code set_source_code has_source_code
        instance_from_id str_to_var bytes_to_var bytes_to_var_with_objects dict_to_inst inst_to_dict decode_var to_native from_native
        resource_path set_path set_path_cache take_over_path load_path
        save_png save_jpg save_webp save_exr save_dds save_to_wav load_from_file load_dynamic_font load_bitmap_font set_file
        get_window get_last_exclusive_window get_embedded_subwindows gui_get_focus_owner push_input push_text_input push_unhandled_input
        propagate_call propagate_notification call_thread_safe call_deferred_thread_group set_thread_safe set_deferred_thread_group
        notify_thread_safe notify_deferred_thread_group rpc rpc_id rpc_config get_multiplayer multiplayer set_multiplayer_authority
        find_parent get_parent_control get_parent_skeleton get_object get_signal_connection_list get_incoming_connections
        get_nodes_in_group get_first_node_in_group call_group call_group_flags set_group set_group_flags notify_group current_scene
        change_scene_to_file change_scene_to_packed reload_current_scene unload_current_scene set_auto_accept_quit
        advance_expression set_advance_expression root_node set_root_node
        add_sibling replace_by
        add_track track_insert_key track_set_key_value track_set_path
        execute_with_pipe create_process create_instance shell_open shell_show_in_file_manager
        GameProgramOverride GameProcess target_mode hook_log_path sender_name also_publish_spout
        """);

    /// <summary>Allowed only in the form that <see cref="GuardScript"/> can follow.</summary>
    public static readonly HashSet<string> Special = Set("""
        call callv call_deferred get set set_deferred get_indexed set_indexed emit_signal connect disconnect is_connected tween_property set_meta
        get_node get_node_or_null has_node get_node_and_resource has_node_and_resource get_parent get_parent_node_3d get_tree get_viewport
        owner get_owner load preload create Callable Signal
        """);

    /// <summary>
    /// Decides which program ProcessCapture hooks. The player chooses it, not the package. A script may use the name for
    /// itself, but not on another object, which could be a capture.
    /// </summary>
    public const string CaptureTarget = "target";

    /// <summary>The few harmless things of classes that are closed.</summary>
    public static readonly HashSet<string> OpenParts = Set("RenderingServer.get_video_adapter_name RenderingServer.frame_post_draw RenderingServer.frame_pre_draw");

    /// <summary>After one of these a node may stand higher in the tree than its scene says.</summary>
    public static readonly HashSet<string> Moves = Set("remove_child reparent");

    /// <summary>What may follow get_tree() and get_viewport(). The tree and the main window themselves lead to all of XRCade.</summary>
    public static readonly HashSet<string> OfTree = Set("create_timer create_tween process_frame physics_frame get_frame");
    public static readonly HashSet<string> OfViewport = Set("get_camera_3d get_visible_rect");

    public static readonly HashSet<string> DeniedProperties = Set("""
        source_code script/source resource_path _bundled uri advance_expression GameProgramOverride GameProcess target_mode hook_log_path sender_name also_publish_spout
        """);

    /// <summary>Whole texts that name a way out. Everything that needs a name only takes a text it can check, this is one more net.</summary>
    public static readonly HashSet<string> DeniedTexts = Set("""
        get_script set_script source_code script/source instance_from_id str_to_var bytes_to_var_with_objects take_over_path
        create_process execute_with_pipe shell_open create_instance change_scene_to_file
        OS FileAccess DirAccess ResourceSaver ResourceLoader ClassDB Engine ProjectSettings EditorInterface Expression GDScript CSharpScript
        JavaClassWrapper JavaScriptBridge GDExtensionManager NativeMenu DisplayServer IP HTTPClient HTTPRequest WorkerThreadPool PCKPacker
        PlayRoom AvatarShare InStoreConnect AddOns
        """);

    public static readonly HashSet<string> Annotations = Set("""
        onready icon static_unload abstract warning_ignore warning_ignore_start warning_ignore_restore export export_category export_color_no_alpha
        export_custom export_enum export_exp_easing export_flags export_flags_2d_navigation export_flags_2d_physics export_flags_2d_render
        export_flags_3d_navigation export_flags_3d_physics export_flags_3d_render export_flags_avoidance export_group export_multiline
        export_node_path export_placeholder export_range export_storage export_subgroup
        """);

    /// <summary>Files of XRCade that hold no code. Anything else needs to be in <see cref="GuardRules.Scripts"/>.</summary>
    public static readonly HashSet<string> SharedTypes = Set("png jpg jpeg webp svg glb gltf obj wav ogg mp3 ttf otf gdshader gdshaderinc tres material mesh");

    private static readonly Dictionary<string, PackageAbilities> Abilities = new(StringComparer.Ordinal)
    {
        ["GameKeys"] = PackageAbilities.Keys, ["PressArea"] = PackageAbilities.Keys, ["Area3DToKeyPress"] = PackageAbilities.Keys | PackageAbilities.IoBoard,
        ["GameSerialPort"] = PackageAbilities.Serial,
        ["SerialEndpoint"] = PackageAbilities.Serial, ["GameIoBoard"] = PackageAbilities.IoBoard, ["GameTouch"] = PackageAbilities.Touch,
        ["TouchScreenArea"] = PackageAbilities.Touch, ["FunctionWatch"] = PackageAbilities.Watch, ["GameLeds"] = PackageAbilities.Watch, ["GameNotes"] = PackageAbilities.Watch,
        ["GameCamera"] = PackageAbilities.Camera, ["CardReader"] = PackageAbilities.CardFile, ["SharedGame"] = PackageAbilities.Share,
    };

    private static readonly (PackageAbilities Ability, string Text)[] Texts =
    {
        (PackageAbilities.Keys, "press keys on this PC"), (PackageAbilities.Serial, "use the game's serial ports"), (PackageAbilities.IoBoard, "press buttons and insert coins"),
        (PackageAbilities.Touch, "touch the game's screen"), (PackageAbilities.Watch, "watch functions inside the game"),
        (PackageAbilities.Camera, "show the room to the game's camera"), (PackageAbilities.CardFile, "write a card number to the game's card file"),
        (PackageAbilities.Share, "show the game to players in your room"),
    };

    public static PackageAbilities AbilityOf(string className) => Abilities.GetValueOrDefault(className);

    public static string Describe(PackageAbilities abilities) => string.Join(", ", Texts.Where(t => abilities.HasFlag(t.Ability)).Select(t => t.Text));

    /// <summary>C# members are written LikeThis, those of Godot like_this and constants LIKE_THIS.</summary>
    public static bool IsPascal(string name) => name.Length > 0 && char.IsAsciiLetterUpper(name[0]) && name.Any(char.IsAsciiLetterLower);

    public static bool IsConstant(string name) => name.Length > 0 && char.IsAsciiLetterUpper(name[0]) && !name.Any(char.IsAsciiLetterLower);
}
