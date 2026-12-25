using System.Linq;
using Godot;
using Xrcade.Play;

/// <summary>Reads and drives rooms over the internet for play_test.gd.</summary>
public partial class FriendsTest : RefCounted
{
    private static InternetRooms Net => PlayRoom.Instance.Internet;

    public string Code => Net.Code;
    public string Reply => Net.Reply;
    public string Problem => Net.Problem;
    public string Invitation { get; private set; } = "";

    /// <summary>Codes and texts of the rooms in the list, once <see cref="Look"/> is done.</summary>
    public string[] Found { get; private set; }
    public bool Looking { get; private set; }

    public async void Look()
    {
        Looking = true;
        Found = (await Net.FindRooms() ?? System.Array.Empty<OpenRoom>()).SelectMany(r => new[] { r.Code, $"{r.Name}, {r.Players}, {string.Join(", ", r.Cabinets)}" }).ToArray();
        Looking = false;
    }

    public string Password => Net.Password;
    /// <summary>What "Paste" of the menu finds. The clipboard of the PC stays as it is.</summary>
    public void SetClipboard(string text) => Xrcade.UI.OnScreenKeyboard.Clipboard = () => text;
    public bool WantsPassword => Net.Locked != null;
    public void Join(string code, string password) => PlayRoom.Instance.JoinCodeAt(code, password, null);

    /// <summary>The hum of the test instead of the microphone. The noise suppression would rightly take it for noise.</summary>
    public void LetHumThrough()
    {
        VoiceChat.NoiseFilterOn.Value = false;
        VoiceChat.MicrophoneOn.Value = true;
        PlayRoom.Instance.Voice.SetProcess(false);
    }

    public void Mute() => PlayRoom.Instance.Players.First().Muted = true;
    public void SendOut() => PlayRoom.Instance.SendOut(PlayRoom.Instance.Players.First());
    public void Invite() => Net.Invite(text => Invitation = text ?? "failed");
    public string TakeReply(string text) => Net.TakeReply(text);
}
