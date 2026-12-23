// Back-to-back stop-the-world collections from several threads. A thread's suspend signal can then arrive while it is still
// leaving the signal handler of the previous collection. If that signal is lost, every thread waits forever, so the caller
// runs this with a time limit.
int seconds = int.Parse(args[0]), collectors = int.Parse(args[1]);
var watch = System.Diagnostics.Stopwatch.StartNew();
bool Running() => watch.Elapsed.TotalSeconds < seconds;

var threads = new List<Thread>();
for (int i = 0; i < collectors; i++)
    threads.Add(new Thread(() => { while (Running()) GC.Collect(0); }));
// Waiting threads must be suspended too; most of a real process waits.
for (int i = 0; i < 8; i++)
    threads.Add(new Thread(() => { while (Running()) Thread.Sleep(1); }));
foreach (var t in threads) t.Start();
foreach (var t in threads) t.Join();
Console.WriteLine($"DONE {GC.CollectionCount(0)} collections in {watch.Elapsed.TotalSeconds:F0} s");
