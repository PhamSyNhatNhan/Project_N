using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// One question on its way: written by the main thread before it is handed over, answered by the worker, read by the main thread again after `Collect` returned it.
public class PNGridPathJob
{
    public PNGridPathQuery Query;
    public PNGridPathResult Result;
    public Exception Error;
    // Set by the main thread when nobody waits for the answer any more: a job that did not start yet is skipped.
    public volatile bool Dropped;
}

// EN: Runs path questions off the main thread, one at a time and in the order they came. There is no thread of its own to stop: a pool task runs while questions wait and ends with the last one, so nothing is left behind when a
//     world closes, Play stops or the scripts are loaded again.
// VI: Chạy các lượt tìm đường ngoài luồng chính, lần lượt theo thứ tự. Không giữ luồng riêng: hết câu hỏi là việc nền tự kết thúc, nên đóng world hay dừng Play không sót lại gì.
public sealed class PNGridPathWorker
{
    private readonly object gate = new object();
    private readonly Queue<PNGridPathJob> waiting = new Queue<PNGridPathJob>(), answered = new Queue<PNGridPathJob>();
    private readonly PNGridPathSearch search = new PNGridPathSearch();
    private bool running, stopped;
    // Questions handed over whose answers were not collected yet.
    public int Count { get { lock (gate) return waiting.Count + answered.Count + (running ? 1 : 0); } }
    public bool Idle { get { lock (gate) return !running && waiting.Count == 0; } }

    public void Submit(PNGridPathJob job)
    {
        if (job?.Query == null) throw new ArgumentNullException(nameof(job));
        lock (gate)
        {
            if (stopped) throw new ObjectDisposedException(nameof(PNGridPathWorker));
            waiting.Enqueue(job); if (running) return; running = true;
        }
        Task.Run(Drain);
    }

    private void Drain()
    {
        while (true)
        {
            PNGridPathJob job;
            lock (gate) { if (stopped || waiting.Count == 0) { running = false; return; } job = waiting.Dequeue(); }
            if (!job.Dropped) try { job.Result = search.Run(job.Query); } catch (Exception e) { job.Error = e; }
            lock (gate) if (!stopped) answered.Enqueue(job);
        }
    }

    public bool TryCollect(out PNGridPathJob job)
    { lock (gate) { job = answered.Count > 0 ? answered.Dequeue() : null; return job != null; } }

    // Nothing is answered any more; a question being searched right now runs to its end (milliseconds) and is thrown away.
    public void Stop() { lock (gate) { stopped = true; waiting.Clear(); answered.Clear(); } }
}
