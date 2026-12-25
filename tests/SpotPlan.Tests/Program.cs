using System;
using System.Collections.Generic;
using System.Linq;
using Xrcade.Cabinets;

int failed = 0;
SpotPlan.Spot[] spots = { new("middle", 0), new("right", 0), new("narrow", 1.2f) };
SpotPlan.Cabinet wide = new("wide", 1.95f), slim = new("slim", 1.05f), third = new("third", 1f), fourth = new("fourth", 1f);
SpotPlan.Cabinet[] all = { wide, slim, third, fourth };

string Fill(SpotPlan.Cabinet[] cabinets, params (string Spot, string Cabinet)[] saved) =>
    Text(SpotPlan.Fill(spots, cabinets, saved.ToDictionary(s => s.Spot, s => s.Cabinet)));
string Put(string spot, SpotPlan.Cabinet cabinet, params (string Spot, string Cabinet)[] plan) =>
    Text(SpotPlan.Put(plan.ToDictionary(s => s.Spot, s => s.Cabinet), spots.First(s => s.Id == spot), cabinet, spots, all));
string Text(Dictionary<string, string> plan) => string.Join(" ", spots.Where(s => plan.ContainsKey(s.Id)).Select(s => $"{s.Id}={plan[s.Id]}"));
void Check(string got, string expected, string what)
{
    if (got == expected)
        return;
    failed++;
    Console.WriteLine($"FAIL  {what}: '{got}', expected '{expected}'");
}

Check(Fill(new[] { wide }), "middle=wide", "one cabinet takes the first spot");
Check(Fill(new[] { wide, slim }), "middle=wide right=slim", "in scene order");
Check(Fill(new[] { wide, slim }, ("right", "wide")), "middle=slim right=wide", "a saved place comes first");
Check(Fill(new[] { slim }, ("RIGHT", "SLIM")), "right=slim", "ids ignore upper and lower case");
Check(Fill(new[] { wide }, ("narrow", "wide")), "middle=wide", "a saved place that has become too narrow");
Check(Fill(new[] { wide }, ("gone", "wide")), "middle=wide", "a saved spot that the room no longer has");
Check(Fill(new[] { wide }, ("right", "slim")), "middle=wide", "a saved cabinet that is not chosen leaves its spot free");
Check(Fill(new[] { slim }, ("middle", "slim"), ("right", "slim")), "middle=slim", "a cabinet stands only once");
Check(Fill(all), "middle=wide right=slim narrow=third", "without a free spot it is left out");
Check(Fill(new[] { third, wide, new("wide2", 1.9f), slim }), "middle=third right=wide narrow=slim", "too wide for the last spot");
Check(Text(SpotPlan.Fill(Array.Empty<SpotPlan.Spot>(), all, new Dictionary<string, string>())), "", "a room without spots");

Check(Put("right", slim, ("middle", "wide")), "middle=wide right=slim", "into an empty spot");
Check(Put("right", wide, ("middle", "wide")), "right=wide", "moving leaves the old spot empty");
Check(Put("right", wide, ("middle", "wide"), ("right", "slim")), "middle=slim right=wide", "two change places");
Check(Put("middle", slim, ("middle", "wide"), ("narrow", "slim")), "middle=slim", "the other one does not fit in the old spot");
Check(Put("middle", third, ("middle", "wide")), "middle=third", "a new one replaces the old one");
Check(Put("middle", wide, ("middle", "wide")), "middle=wide", "the same again");

Console.WriteLine(failed == 0 ? "spot plan: all checks passed" : $"spot plan: {failed} checks FAILED");
return failed;
