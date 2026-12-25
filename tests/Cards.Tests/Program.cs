using System;
using System.IO;
using System.Linq;
using Xrcade.Cards;

int failed = 0;
void Check(bool ok, string what)
{
    if (ok)
        return;
    failed++;
    Console.WriteLine($"FAIL  {what}");
}
bool Throws<T>(Action run) where T : Exception
{
    try { run(); return false; }
    catch (T) { return true; }
}

const string Number = "01234567890123456789", Other = "98765432109876543210";
Check(CardNumber.IsValid(Number), "20 digits are a card number");
Check(!CardNumber.IsValid(Number[1..]) && !CardNumber.IsValid(Number + "0") && !CardNumber.IsValid("0123456789012345678A") && !CardNumber.IsValid(null), "anything else is not");
Check(CardNumber.Clean(" 0123-4567 8901x2345\n6789") == Number, "spaces and dashes are dropped");
Check(CardNumber.Grouped(Number) == "0123 4567 8901 2345 6789" && CardNumber.Grouped("01234") == "0123 4", "groups of four");
Check(CardNumber.Short(Number).EndsWith("6789") && !CardNumber.Short(Number).Contains("2345"), "the short form hides the rest");
var random = Enumerable.Range(0, 2000).Select(_ => CardNumber.Random()).ToList();
Check(random.All(CardNumber.IsValid) && random.Distinct().Count() == random.Count && !random.Any(n => n[0] == '3'), "random numbers");

string root = Path.Combine(Path.GetTempPath(), "xrcade-cards-" + Guid.NewGuid().ToString("N"));
try
{
    string At(string relative, string text)
    {
        string path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }
    string card = At("bin/device/card.txt", Number);
    At("bin/device/phone.txt", "0123456789ABCDEF\n");
    At("bin/readme.txt", "20 digits go here");
    At("bin/deep/er/card.txt", Other);
    At("game/deep/bin/game.exe", "");
    string Folder(string relative) => Path.GetFullPath(Path.Combine(root, relative));

    Check(CardFile.Find(new[] { Folder("game/deep/bin"), Folder("bin") }).SequenceEqual(new[] { card }), "found in the helper's folder by its content");
    Check(CardFile.Find(new[] { "", Folder("nowhere") }).Count == 0, "folders that do not exist");
    string second = At("bin/device/card2.txt", " 9876 5432 1098 7654 3210 \r\n");
    Check(CardFile.Find(new[] { Folder("bin") }).Count == 2, "two files are both reported");
    Check(CardFile.Read(second) == (CardFile.State.Card, Other), "white space in the file");

    CardFile.Write(card, Other);
    Check(File.ReadAllBytes(card).Length == 20 && File.ReadAllText(card) == Other, "written as 20 plain bytes");
    string empty = At("bin/empty.txt", ""), settings = At("bin/settings.ini", "[a]\nb=1");
    CardFile.Write(empty, Number);
    CardFile.Write(Folder("bin/new.txt"), Number);
    Check(File.ReadAllText(empty) == Number && File.ReadAllText(Folder("bin/new.txt")) == Number, "empty and new files");
    Check(Throws<InvalidDataException>(() => CardFile.Write(settings, Number)) && File.ReadAllText(settings) == "[a]\nb=1", "another file is left alone");
    Check(Throws<ArgumentException>(() => CardFile.Write(card, "123")) && File.ReadAllText(card) == Other, "no half numbers");
    File.SetAttributes(card, FileAttributes.ReadOnly);
    Check(Throws<UnauthorizedAccessException>(() => CardFile.Write(card, Number)), "a read-only file is an error");
    File.SetAttributes(card, FileAttributes.Normal);
}
finally
{
    Directory.Delete(root, true);
}

Console.WriteLine(failed == 0 ? "PASS  all card checks" : $"FAIL  {failed}");
return failed == 0 ? 0 : 1;
