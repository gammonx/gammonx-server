# GammonX Mars Training Console

The console application provides tools for generating data, training models, and analyzing training results. Select a mode when the application starts:

1. **Generate Training Data** – Runs self-play games using the selected game variant and evaluation services. It writes labeled training rows, trajectory and game sidecars, and any enabled exploration or search diagnostics.

2. **Train Mode** – Trains a neural network from an existing training dataset. The prompts select the input data, model configuration, training parameters, and output location for the saved model.

3. **Merge and Shuffle Mode** – Combines training datasets and their sidecars, shuffles whole games by the validation seed, and keeps training and trajectory rows aligned.

4. **Noise Floor Mode** – Evaluates repeated or comparable positions to estimate the model's prediction noise. This helps distinguish meaningful prediction differences from variation caused by evaluation noise.

5. **Tournament Mode** – Runs games or a tournament between trained models. Use it to compare model strength through match results rather than only through training loss.

6. **Tournament Mode against wildbg** – Runs the selected model against GNU Backgammon, referenced by the application as `wildbg`. This provides an external playing-strength comparison.

7. **Rebuild TD targets** – Recalculates temporal-difference targets from training rows, trajectory data, and game metadata. This is useful when changing TD-lambda, discount gamma, or the number of output heads without generating new games.

8. **Select random replay games** – Creates a smaller dataset by randomly selecting complete games from replay or training data. The related position, trajectory, and game-metadata files are copied together so the selected games remain consistent.

9. **Analyze score-gap diagnostics** – Reads exploration diagnostics and summarizes the difference between the best and second-best candidate scores. It also reports score-gap percentiles, exploration choices, and groups results by game mode, game phase, opponent, and candidate count.

10. **Audit trajectory output constraints** – Checks whether recorded trajectory predictions satisfy the expected probability ranges and hierarchy rules. Optionally evaluates a current model on the same positions to compare source-model and current-model constraint violations.

## Model metadata

Models own their configuration through `INetModel.Metadata`. `Save(path)` writes the weights
and a `<path>.meta.json` sidecar together. Metadata includes the model filename (with its
extension), game mode, architecture, output semantics, and any configured training inputs
and settings. Saving under a different filename updates the metadata name.

Configure a run with `model.ConfigureTraining(new NetTrainingMetadata(...))`, then call
`NetTrainer.Train(model)`. For continued training, load the parent with
`NetModelFactory.CreateForModel(...)` first and configure the new run's paths and settings.
The loaded architecture and output semantics are preserved. Training paths in previously
saved metadata describe that earlier run; inference does not require those files.

Version 1 sidecars and legacy models without sidecars remain supported. Missing historical
training settings remain unknown, and the next save writes the current metadata version.
The `.dat` weight format is unchanged. Keep the weights and their sidecar together when
copying or embedding a model. A save stages both files before replacing them, but the pair
cannot be replaced atomically as a single filesystem operation.

Every model in `GammonX.Mars.Server/NeuralNets/{modus}` also has a converted
`training_net.onnx` and a `training_net.parity.json` fixture. The Mars server embeds and
runs only the `.onnx`; the `.dat` and its sidecar stay next to it as the conversion
source. After promoting a new `.dat`,
regenerate both as described in the
[model promotion workflow](../../../scripts/mars-onnx-export/README.md#model-promotion-workflow);
the parity tests fail while the `.dat` and the fixture differ. The converter only accepts
version 2 sidecars, so re-save older models first.

## Fevga and Plakoto outcomes

New Fevga and Plakoto training uses architecture B with three physical outputs:
`pWin,pGammonWin,pGammonLoss`. Fevga B is `216 > 384 > 192 > 96 > 3`;
Plakoto B is `266 > 440 > 220 > 110 > 3`. Monotonic cumulative output is the
training default; independent sigmoid output remains selectable. Monotonic heads
satisfy `pGammonWin <= pWin` and `pGammonLoss <= 1 - pWin`.

Architecture A retains the original single-output networks for inference and
tournaments, including `.dat` files without metadata and historical version-1
metadata. A cannot resume training with the new datasets. Train a new B model;
there is no automatic weight or dataset conversion. B checkpoints must travel
with their `.dat.meta.json` files, including when promoted to the server, because the
converter reads the layout from the sidecar.

Training CSVs contain 216 or 266 features followed by exactly the three labels
above. Regenerate old single-label datasets; training, merging, and TD rebuilding
validate the expected headers. No legacy CSV or sidecar fallback is provided.

Inference, trajectory sidecars, and in-memory TD targets keep the shared order
`[pWin, pGammonWin, pBackgammonWin, pGammonLoss, pBackgammonLoss]`, with both
backgammon fields zero for these variants. CSV export selects indices 0, 1, 3;
BCE trains only the three actual outputs. Training and trajectory audits report
gammon hierarchy violations using the same constraint models as DefaultNet.

Move selection and search use cubeless point equity:
`2 * pWin - 1 + pGammonWin - pGammonLoss`. Legacy A models use `2 * pWin - 1`.
This changes their former raw-probability score scale, including comparisons with
terminal replies. Exploration and selective-search gap thresholds now measure
points; review thresholds previously tuned to probability gaps (for legacy A,
the corresponding non-terminal gap doubles). No empirical retuning is implied.

## Tournament evaluation

Both tournament modes measure actual cubeless points per game from model A's perspective: singles are worth +/-1, gammons +/-2, backgammons +/-3, and genuine draws 0. Outcome types determine cubeless scores, independently of the doubling cube. The report leads with average points and an approximate 95% confidence interval. Win counts and decisive-game win rate remain secondary information.

To compare a candidate with the champion, select the candidate as A and the champion as B. A is reported as stronger only when the entire point-equity interval is above zero; B is stronger when it is entirely below zero. Otherwise the result is inconclusive. A higher win rate alone cannot establish superiority, and an inconclusive result does not establish equivalence. Promotion remains a manual decision.

The interval uses the sample standard error and a large-sample normal approximation with multiplier 1.96. At least 100 completed games and nonzero observed score variance are required to report an interval; this minimum does not guarantee adequate power. Genuine draws count as scored games, while unfinished or failed games are discarded. Any discarded or unprocessed games make the promotion verdict inconclusive; completed-game statistics remain diagnostic.

Choose the tournament size before starting and use its final report for the decision. Progress estimates are informational: repeatedly extending a run until its interval excludes zero does not preserve the stated confidence level. This interval assumes independent games; paired dice and sequential stopping need different analysis.

## Resuming a Mars game for a rollout

`SelfPlayRunner.RunContinuationAsync` resumes a cloned afterstate with a supplied dice service and a single fixed Mars evaluator for both players. Pass the color due to roll and the number of turns already completed. Both sides play their highest-ranked move at the supplied search level. The result contains the original mover's cubeless outcome and the absolute final turn number. A game still unfinished at turn 250 returns `GameResult.Unknown`. A bearoff on turn 250 counts as completed.

### Position IDs and rollout labels

`GnuBgPositionId.Encode(board, nextIsWhite)` and `Decode(positionId, nextIsWhite)` in `GammonX.Engine.Services` convert standard backgammon checker positions to and from the 14-character GNUbg ID used in WildBG's `position_id` column. Supply the color that rolls next in Mars. The same ID can be decoded with either color on roll. GNUbg stores each side's points from its own ace through its bar, starting with the player who just moved. Bearoffs follow from fifteen checkers per side. Keep the completed turn number in the Mars snapshot. WildBG CSV probabilities describe the on-roll player. To use them as mover-perspective labels, take `[1-win, lose_g, lose_bg, win_g, win_bg]`.

`PositionRollout.RunAsync` derives a separate deterministic dice stream for every zero-based trial using the seed and canonical Position ID. It counts six exclusive cubeless results from the original mover's perspective and reports turn-limit exits in `Unfinished`. `GetLabels()` divides cumulative outcome counts by `Completed` and requires at least one completed trial.

### Capture a frozen rollout batch sample

Choose console mode 12 and provide a Default Backgammon checkpoint and a JSON output path. For a new file the console asks for the seed, worker count, contact and race counts (either may be zero), and an optional benchmark sample from the same checkpoint to exclude. It plays independent greedy full 2-ply Mars games. Each game targets contact or race and uniformly samples one nonterminal afterstate in that phase, including forced passes. A new game supplies any missing or duplicate position.

The file stores the requested positions in each phase. Each Position ID encodes the board relative to the next player. The record also includes game ID, mover, turn, phase, 216 features and five raw 1-ply outputs from the mover's perspective. The header records the weights and metadata hashes, seed, search policies, training assembly revision and build ID. Before publishing the sample, mode 12 reloads it and checks every feature exactly and each raw prediction within 0.00001. Select an existing file with the same checkpoint to verify it again. Generation uses CPU inference.

### Run the frozen rollout batch

Choose mode 13, then supply the capture checkpoint, frozen sample JSON, a new output directory and the number of positions to process concurrently and the trial count per position and validation percentage. The console verifies the sample and checkpoint, then plays the requested number of deterministic cubeless continuations per board using frozen 1-ply Mars on both sides. Worker count affects throughput. Trial seeds come from the sample seed, position ID and trial index.

A positive validation percentage assigns whole source games to a deterministic, phase-stratified `training.val.csv`. The report lists validation game IDs. The output directory contains `training.csv` in verified sample order and `report.json` with the same ordering. Only positions with all requested trials completed receive training rows. For every position the report records exclusive counts, turn-limit exits, inclusion status, raw and rollout equity, and the standard error of the mean terminal score. Phase differences are the unweighted mean absolute equity differences on fully sampled positions. Timing covers simulation and outcome aggregation. The console reads the exported CSV through the trainer's CSV-to-binary reader and verifies the features, cumulative probabilities and terminal equity before publishing both files.

## Search-assisted TD

Each recorded after state stores one outcome prediction: the played move's two-ply evaluation when searched, otherwise its one-ply evaluation. If no prediction is available, the recorder evaluates Model A directly. Model B supplies moves in dual-model games; Model A remains the teacher for those positions.

All labels use ordinary TD(lambda), blending recorded future predictions with the final game result. Search improves those bootstrap estimates; the current position's prediction does not directly replace its label. With lambda = 1, labels depend only on terminal outcomes. Use lambda below one for searched predictions to affect labels.

Trajectory sidecars store one canonical prediction vector in the nine-column format. Readers require this current format. Rebuilding applies TD(lambda) to that single recorded prediction. A raw-only comparison requires re-evaluating the teacher or generating one-ply data; no separate raw vector or search-assistance flag is retained. Prediction variance and constraint diagnostics describe the recorded evaluations.

## Validation Splits

Training-data generation and shuffle mode assign complete games to training or validation with a stable hash of the game ID and validation seed. The default seed is `17`. Reusing the seed keeps an existing game's partition unchanged when files are reordered, merged, or extended with new games.

The requested 85/15 ratio is probabilistic, so exact row counts can vary. This creates stable membership, not a frozen cross-generation benchmark: newly generated games still add new validation positions. Use a separately retained validation dataset when candidates from different generations must be compared against exactly the same games.

## Large datasets

Generation stages completed games and their sidecars on disk as self-play runs. Merge reads each training CSV alongside its trajectory sidecar and sorts the paired rows in bounded batches. Memory use depends on the sort buffers and, during generation, the number of active workers and queued games. Both modes can produce datasets larger than available RAM.

Allow free space in the output directory for the complete new CSV set and temporary sort files while existing inputs and outputs still occupy disk space. Both modes stage files in a `.mars-dataset-*` directory and publish the set after processing succeeds. When merging in place over an existing training and validation pair, supply both CSVs as inputs. To merge only one partition, choose a fresh output basename. When a replacement fails, the console attempts to restore the previous files and reports the backup directory if restoration fails. A forced process exit can leave scratch files behind.

Press **Ctrl+C** during self-play to stop early and publish the completed games under the `.partial.csv` basename. If those games produce only one partition, the partial training file contains every completed row and the partial validation file contains only its header. A completed run still requires both partitions to contain rows.

Publishing a generated dataset removes earlier exploration and search sidecars for its output basename when the corresponding diagnostic is disabled. The average turns per game includes every returned game result with a turn count, even when its samples were discarded. The console omits the average when there are no such results.

The binary reader schedules only nonempty producer ranges. An empty selection finishes immediately and cache read errors propagate to the consumer.

**Train Mode** builds row-order arrays in memory and has a separate dataset size limit.

Choose a number at the `Select mode:` prompt and follow the prompts for paths, model settings, and other options. Most modes read or write CSV files in the current working directory unless another path is provided.

### Recover interrupted Backgammon generation

If the process exited during self-play, keep the entire hidden scratch directory. The [recovery script](../../../scripts/recover-mars.py) reads `dataset.games.csv` and the original `rows/0-*.run` files. It supports 216-feature Backgammon self-play before the merge starts. Run it with Python 3.9 or newer after the generator has stopped. It uses only the standard library.

From the repository root, substitute the actual scratch path and a new output directory outside it.

```bash
python3 scripts/recover-mars.py /data/.mars-dataset-REPLACE_WITH_ID /data/recovered
```

Recovery preserves the stored training and validation split, row order and labels. It writes `recovered.csv`, `recovered.val.csv`, both matching trajectory files and `recovered.games.csv`. It excludes incomplete games and rows without complete metadata. Rows held only in memory and optional diagnostic sidecars cannot be recovered by this script. Keep the scratch directory until you have verified the results.

To finish a larger run, generate the remaining games under a fresh basename. In mode 3 include both partitions of each dataset, use the original validation seed and choose a new output basename.

### Diagnose a Linux process crash

Copy [diagnose-mars.sh](../../../scripts/diagnose-mars.sh) beside the Linux executable and run `bash ./diagnose-mars.sh`. The script records console output, memory use and thread counts in the private directory printed at startup. It enables full crash dumps for the self-contained single-file Linux publish. That publish does not support JSON crash reports.

Check dump collection on the target machine before a long run. Start a separate test instance with the launcher and leave it at the initial mode selection prompt. From another terminal, find the PID in that instance's `host.txt`, verify it with `ps -p PID -o pid,args`, and run `kill -s SEGV PID` with that PID to deliberately crash the idle test instance. Confirm that a nonempty `mars-*.dmp` appears and review `createdump.log`. This test must use an idle instance so it cannot interrupt data generation. Full dumps contain process memory and may be large. Keep them private.

## Search diagnostics in batch mode

- Run `./GammonX.Mars.Training search --plan /path/plan.json --run /path/run --stage validate`. Without arguments the menu remains available.
- Supply a v2 search plan with a nonempty experiment name, Backgammon checkpoint path relative to the plan, SHA-256 digests, resource limits, independent seeds and search options.
- When `execution.remoteConsoleOnly` is true, set `MARS_REMOTE_RUN=1` on the designated host. The launcher verifies the host. The flag is an operator safeguard.
- Validation checks the checkpoint and appended metadata against the expected cumulative architecture B model and runs a 216-feature prediction.
- Use one run directory per binary and plan. A lock prevents concurrent changes. Check the exit code and stage completion marker. Ctrl+C requests cancellation.
- A decision observer can score alternative boards before the move is played. It matches Expert evaluations by Position ID without changing the original ranked moves or TD labels.
- After validation run the same command with `--stage smoke` (20 separate games), then `--stage pilot`. Stages require verified predecessors. Set OMP and MKL thread counts to 1 per CPU worker.
- Each stage writes ordered gzip JSON Lines shards. Each row identifies a game, turn, Position ID, roll, phase, search reason and timing. The nested candidates are in Hard rank order. Each includes a next-roller ID, moves, features and mover-perspective predictions and ranks. `winner` is the zero-based Expert choice. The first entry is the Hard choice. The array length gives search coverage against `legal`. The next roller is the opposite of `white`. The run and stage identify the stream.
- A sibling JSON marker binds each complete shard to its SHA-256, game range, schema and counts. Resume replays one game per shard and recovers from the first unsealed range. Progress and the final report live in the stage directory. The pilot counts the first requested eligible decisions and reports final-shard overshoot.
- Pilot selection simulates the configured policies on random full audits. Reported policy recall excludes the audit override. Full and selective timings replay the first game of each shard separately. Bear-off denotes a race where the mover has borne off a checker.
- The pilot data is diagnostic only. The observer checks finite probabilities in [0, 1], cumulative hierarchy at the Mars validation tolerance (1e-6) and equity within 1e-5. It logs small hierarchy inversions without changing teacher outputs. The stage leaves existing network files, CSVs and trajectories unchanged.

## Frozen search datasets

- Run the `search` command with `--stage prepare` after smoke. Supply a new plan with the selected gap, K and audit probability under `search`. The original pilot remains separate.
- `preparation` specifies validation and benchmark sizes, train, extraRandom and replay budgets, maximum combined turns, goal and minimum rows, lambda, shardGames and distinct seeds named validation, benchmark, train, random and replay.
- Whole games belong to one stream. Reserve validation and benchmark decisions (position and dice) and all their afterstates first. Draw a uniform validation candidate before filtering. Score the student on every benchmark candidate and use exact terminal scores.
- Reserve unbiased audits for the random pool. Mine complete A/B pairs and shifted agreements from selective decisions. Generate separate seeded Hard replay via the existing TD recorder. Keep row IDs and pair roles in adjacent JSONL. Do not supply these maps to trajectory readers.
- `prepare/datasets.json` records file hashes, split counts, quotas and timings. The random, hard and mixed directories share `prepare/training.val.csv`. Mixed uses 50% hard, 15% agreement, 10% random and 25% replay. Below the minimum, keep source shards and report zero published rows.
- The run lock and completion hash protect publication. An interrupted preparation rebuilds the pools in original order from verified games. Use an empty run directory for a different plan.

## Resumable search trials

- After smoke, use `search --plan /path/plan.json --run /path/run --stage trial --recipe mixed --name candidate`. Choose random, hard or mixed. Supply `--import-run /path/other-run` for a verified preparation from an identical plan and teacher. A separate run per student isolates checkpoints and caches.
- Set the trial deadline under `limits.taskMinutes.trial`, training seed under `seeds.training`, and `training` fields epochsMax, batchSize (even), learningRate, earlyStoppingPatience and minimumDelta. Set `evaluation.screenHardGames` to at least 100.
- Each epoch stores a normal model, metadata, AdamW state, CPU RNG state and row-weighted metrics in a dedicated directory. Resume by repeating the command. The scheduler replays validation loss history. Epoch zero competes for best BCE. A single ordered producer and seeded two-row groups preserve pairs.
- Each trial reloads the selected weights for full-candidate benchmark scoring. Distinct students play independent Hard games with alternating colors. Each ordinal has one saved result. A missing interval or discard fails the match. An unchanged parent skips screening.
- For isolated process tests append `--exercise --pause-after 1`. Exit 124 after the sealed epoch is intentional. Repeat without the pause to resume. Exercise reports are diagnostic only and may screen the last distinct checkpoint when epoch zero wins.
- For a separate fixed match use `--stage match --challenger /path/a.dat --opponent /path/b.dat --depth Hard --games 10000 --seed 51001`. Use a fresh run after smoke and a unique seed for each match. The deadline is `limits.taskMinutes.confirm`. Expert is also supported.
- With `--opponent wildbg`, verify the running service on localhost port 8082 and provide its immutable image ID in `MARS_WILDBG_IMAGE`. The service controls dice in that mode. The report records the image and dice policy.
