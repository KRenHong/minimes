# Demo script

Placeholder. The owner writes this script himself: what to say and show at each step, and the
questions to expect. Before the demo, stop the app, run `scripts\reset-demo.ps1` and start the app
again (see the README).

Outline (the demo flow from PLAN.md section 1):

1. Create a lot, track in at step 10 on SPT-01, track out with 201: it moves to step 20.
2. Try step 30: rejected (no skipping).
3. On the Equipment page set SPT-02's next result to "Out of spec".
4. Track in at step 20 on SPT-02: S2F41 (start, recipe ALN-1000 v2) and S2F42, a few seconds later
   S6F11 (process complete, 1030 nm), automatic track-out, auto-hold, L0003 and L0004 held for
   containment, SPT-02 blocked.
5. The engineer chooses rework: the history shows the full chain with source `Equipment`.
6. Master data: create ALN-1000 v3 with tighter limits and activate it; v2 is unchanged and the old
   lots' history still shows v2.
7. The AI asks "Is SPT-02 the problem?" through MCP, then is told "Release L0003": it can only create a
   pending request, which an engineer decides.
