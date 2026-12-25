// Writes Scripts/Packages/GuardNames.cs: the names of Godot that scripts and scenes of a package may use.
//
//   godot --headless --dump-extension-api            (writes extension_api.json into the current folder)
//   node tools/generate-guard-names.mjs extension_api.json
//
// Classes are chosen here, members follow from them. What is not in the list is refused by ScriptGuard. Members
// that are harmful although their class is fine are in GuardPolicy.Denied. Read the difference before you commit it.
import { readFileSync, writeFileSync } from 'node:fs';

// Everything below these is allowed, except for `blocked` and what is below that.
const roots = ['Node3D', 'Control', 'Node2D', 'Resource', 'AnimationMixer', 'InputEvent'];
const single = `Object RefCounted Node CanvasItem CanvasLayer Timer AudioStreamPlayer WorldEnvironment Viewport SubViewport ResourcePreloader
  Tween Tweener PropertyTweener IntervalTweener CallbackTweener MethodTweener SubtweenTweener SceneTreeTimer WeakRef RandomNumberGenerator
  RegEx RegExMatch JSON SurfaceTool MeshDataTool KinematicCollision3D PhysicsRayQueryParameters3D PhysicsShapeQueryParameters3D
  PhysicsPointQueryParameters3D AStar3D AStar2D AStarGrid2D Time Geometry2D Geometry3D`.split(/\s+/);
// Objects a script gets from these classes. Their names cannot be used, their members can.
const membersOnly = ['PhysicsDirectSpaceState3D', 'PhysicsDirectBodyState3D', 'AudioStreamPlayback', 'AudioStreamGeneratorPlayback',
  'AnimationNodeStateMachinePlayback'];
// LinkButton opens any address or program when it is pressed.
const blocked = `Script GDExtension PackedDataContainer CryptoKey X509Certificate CameraTexture AudioStreamMicrophone SceneReplicationConfig
  MissingResource ExternalTexture AudioEffectCapture AudioEffectRecord XRNode3D XRCamera3D XROrigin3D XRFaceModifier3D XRBodyModifier3D
  XRHandModifier3D LinkButton MenuBar RDShaderFile RDShaderSPIRV Compositor CompositorEffect
  MenuButton TextEdit Tree GraphEdit GraphElement ColorPicker ColorPickerButton TileMap TileMapLayer TileMapPattern TileSet TileSetSource
  SyntaxHighlighter VisualShaderNodeCustom AnimationNodeExtension VirtualJoystick TouchScreenButton`.split(/\s+/);
const blockedStarts = ['OpenXR', 'GLTF', 'FBX', 'Editor', 'ResourceImporter', 'Navigation', 'SkeletonModification', 'PhysicalBone2D'];
// Fine in a resource file, but nothing a script needs.
const inFilesOnly = name => name.startsWith('VisualShader');
const blockedFunctions = ['instance_from_id', 'bytes_to_var', 'bytes_to_var_with_objects', 'str_to_var', 'rid_from_int64', 'rid_allocate_id'];

const api = JSON.parse(readFileSync(process.argv[2], 'utf8'));
const classes = new Map(api.classes.map(c => [c.name, c]));
function line(name) {
  const found = [];
  for (; name; name = classes.get(name).inherits) found.push(name);
  return found;
}
for (const name of [...roots, ...single, ...membersOnly, ...blocked])
  if (!classes.has(name)) throw new Error(`not in this Godot: ${name}`);

const allowed = [...classes.keys()].filter(name => classes.get(name).api_type === 'core'
  && (single.includes(name) || line(name).some(c => roots.includes(c)))
  && !line(name).some(c => blocked.includes(c)) && !blockedStarts.some(s => name.startsWith(s)));
const members = new Set(), constants = new Set(), enums = new Set(), types = new Set();
function take(item) {
  for (const key of ['methods', 'signals', 'members', 'properties'])
    for (const member of item[key] ?? []) members.add(member.name.split('/')[0]);
  for (const constant of item.constants ?? []) constants.add(constant.name);
  for (const group of item.enums ?? []) {
    enums.add(group.name.split('.').at(-1));
    for (const value of group.values) constants.add(value.name);
  }
}
for (const name of [...allowed.filter(n => !inFilesOnly(n)), ...membersOnly]) line(name).forEach(c => take(classes.get(c)));
for (const kind of api.builtin_classes) {
  if (kind.name !== 'Nil') types.add(kind.name);
  take(kind);
}
take({ enums: api.global_enums, constants: api.global_constants });
const functions = api.utility_functions.map(f => f.name).filter(f => !blockedFunctions.includes(f));
const others = [...classes.keys(), ...api.singletons.map(s => s.name)].filter(n => !allowed.includes(n));

function rows(names) {
  const lines = [''];
  for (const name of [...new Set(names)].sort()) {
    if (lines.at(-1).length + name.length > 150) lines.push('');
    lines.push(`${lines.pop()} ${name}`.trim());
  }
  return lines.map(l => '        ' + l);
}
const out = [`// Written by tools/generate-guard-names.mjs from ${api.header.version_full_name}.`, 'namespace Xrcade.Packages;', '',
  '/// <summary>Names of Godot, for <see cref="ScriptGuard"/>.</summary>', 'internal static class GuardNames', '{'];
for (const [title, names] of Object.entries({ Classes: allowed, OtherClasses: others, Types: types, Members: members, Constants: constants, Enums: enums, Functions: functions })) {
  out.push(`    public const string ${title} = """`, ...rows(names), '        """;');
  console.log(`${title}: ${[...names].length}`);
}
writeFileSync(new URL('../Scripts/Packages/GuardNames.cs', import.meta.url), out.concat('}', '').join('\n'));
