using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

// Looks for a card four times a second: while the key (F24, so nothing is typed anywhere) is down, it reads the
// card file. Writes every card it sees, and when it is gone, into seen.log beside the program.
const int F24 = 0x87;
string folder = AppContext.BaseDirectory, last = "";
string log = Path.Combine(folder, "seen.log");
File.WriteAllText(log, "");
for (int i = 0; i < 4 * 60; i++)
{
    string now = (GetAsyncKeyState(F24) & 0x8000) != 0 ? File.ReadAllText(Path.Combine(folder, "device", "card.txt")) : "";
    if (now != last)
        File.AppendAllText(log, (now.Length > 0 ? now : "gone") + "\n");
    last = now;
    Thread.Sleep(250);
}

[DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
