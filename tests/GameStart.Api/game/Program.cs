using System;
using System.IO;
using System.Threading;

// Writes one line per start with its options and working folder, then runs until a file "stop" is beside it.
string folder = AppContext.BaseDirectory, stop = Path.Combine(folder, "stop");
File.AppendAllText(Path.Combine(folder, "starts.log"), $"{string.Join(' ', args)}|{Path.GetFileName(Environment.CurrentDirectory)}\n");
for (int i = 0; i < 4 * 60 && !File.Exists(stop); i++)
    Thread.Sleep(250);
