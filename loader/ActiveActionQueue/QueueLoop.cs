namespace ActiveActionQueue;

public sealed class LoopView
{
    public bool SaveLoaded { get; init; }
    public bool Offline { get; init; }
    public bool ProcessAlive { get; init; } = true;
    public bool CurrentRunning { get; init; }
    public bool ConditionMet { get; init; }
    public bool ActionStopped { get; init; }
}

public sealed class LoopOutcome
{
    public bool WriteCatalog { get; set; }
    public bool Start { get; set; }
    public string? ActionId { get; set; }
    public StopSpec? Stop { get; set; }
    public bool IndexChanged { get; set; }
    public bool Paused { get; set; }
}

public sealed class QueueLoop
{
    bool _driving;
    bool _catalogWritten;
    bool _waitRunning;

    public QueueLoop(bool driving) => _driving = driving;

    public bool Driving => _driving;

    public void Halt()
    {
        _driving = false;
        _waitRunning = false;
    }

    public void ResetCatalog() => _catalogWritten = false;

    public LoopOutcome Tick(LoopView view, QueuePlan plan)
    {
        var outcome = new LoopOutcome();
        if (!view.SaveLoaded)
            return outcome;

        if (!_catalogWritten && !view.Offline)
        {
            outcome.WriteCatalog = true;
            _catalogWritten = true;
        }

        if (!_driving || !view.ProcessAlive || view.Offline)
            return outcome;

        if (view.ActionStopped)
        {
            _waitRunning = false;
            if (view.ConditionMet && !plan.Paused)
            {
                plan.Index++;
                outcome.IndexChanged = true;
                if (plan.Index >= 0 && plan.Index < plan.Items.Count)
                {
                    Arm(outcome, plan);
                }
            }
            else
            {
                plan.Paused = true;
                outcome.Paused = true;
            }

            return outcome;
        }

        if (!plan.Paused && !view.CurrentRunning && !_waitRunning && plan.Index >= 0 && plan.Index < plan.Items.Count)
            Arm(outcome, plan);

        return outcome;
    }

    void Arm(LoopOutcome outcome, QueuePlan plan)
    {
        var item = plan.Items[plan.Index];
        outcome.Start = true;
        outcome.ActionId = item.ActionId;
        outcome.Stop = item.Stop;
        _waitRunning = true;
    }

    public void CancelArm() => _waitRunning = false;
}
