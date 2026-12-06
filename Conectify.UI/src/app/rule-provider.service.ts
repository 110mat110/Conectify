import { Injectable } from '@angular/core';
import { forkJoin, Observable, of, Subscription } from 'rxjs';
import { catchError, map, switchMap, tap } from 'rxjs/operators';
import { ChangeDestinationRule } from 'src/models/Automatization/ChangeDestinationRule';
import { UserInputRule } from 'src/models/Automatization/UserInputRule';
import { ValueInitRule } from 'src/models/Automatization/ValueInitRule';
import { AutomatizationBase } from 'src/models/automatizationComponent';
import { BefetchAutomatizationService } from './befetch-automatization.service';
import { SetTimeRule } from 'src/models/Automatization/SetTimeRule';
import { SetValueRule } from 'src/models/Automatization/SetValueRule';
import { DecisionRule } from 'src/models/Automatization/DecisionRule';
import { AndRule } from 'src/models/Automatization/AndRule';
import { RuleModel } from 'src/models/Automatization/RuleModel';
import { DelayRule } from 'src/models/Automatization/DelayRule';
import { HttpCallRule } from 'src/models/Automatization/HttpCallRule';
import { EditFunction, FunctionModel } from 'src/models/Automatization/FunctionModel';
import { PortRule } from 'src/models/Automatization/PortRule';
import { RuleConnection } from 'src/models/Automatization/RuleConnection';
import { BehaviourMenuItem } from 'src/models/Automatization/BehaviourMenuItem';
import { EditRule } from 'src/models/Automatization/EditRule';
import { OutputValue, TestValue, TestValueResult } from 'src/models/Automatization/TestValue';

/**
 * Everything the automatization board shows, kept for the whole session. The board is loaded from the
 * server once; a change made on the board is applied to this cache from the answer of the server, so
 * that nothing else has to be reloaded and redrawn.
 */
@Injectable({
  providedIn: 'root',
})
export class RuleProviderService {
  Rules: AutomatizationBase[] = [];
  Functions: FunctionModel[] = [];
  Connections: RuleConnection[] = [];

  /** Everything the service knows, used to label a block with the name of its behaviour. */
  Behaviours: BehaviourMenuItem[] = [];
  /** What the "new rule" menu offers - ports of a function are added from the function itself. */
  SupportedBehaviours: BehaviourMenuItem[] = [];
  private behaviourNames = new Map<string, string>();

  /** Function the board currently shows, empty means the top level. */
  currentFunctionId?: string;

  /** Rules and functions that belong to the level the board shows. */
  visibleRules: AutomatizationBase[] = [];
  visibleFunctions: FunctionModel[] = [];

  /** Points drawn on the current level. A line can only be drawn between two of them. */
  visiblePoints: Set<string> = new Set<string>();

  /** Path from the top level down to the function that is open. */
  breadcrumb: FunctionModel[] = [];

  /** Last value of every output by output id, as the automatization service holds it. */
  outputValues = new Map<string, OutputValue>();
  /** Outputs the last test value went through, marked on the board until the next test or refresh. */
  reachedOutputs = new Set<string>();

  /** Called after anything the board shows changed, so that the page can bring its lines up to date. */
  boardChanged?: () => void;

  private loaded = false;
  private loading?: Subscription;
  /** True while the board is being read from the server. */
  isLoading = false;
  /** Why the last load failed. Shown instead of an empty board, which looked as if there were no rules at all. */
  loadError?: string;
  /** Raised by every change made on the board, a reload that started before one is out of date. */
  private revision = 0;

  constructor(private be: BefetchAutomatizationService) { }

  /** The first visit loads the board, every later one shows the cache at once and refreshes it quietly. */
  ensureLoaded() {
    if (this.loaded) {
      this.RefreshLevel();
    }

    this.Reload();
  }

  /** False until the board was read from the server once, until then an empty board means nothing. */
  get isLoaded(): boolean {
    return this.loaded;
  }

  /** Loads the whole board from the server. Only needed when the server changed more than it reported back. */
  Reload() {
    const startedAt = this.revision;
    this.loading?.unsubscribe();
    this.isLoading = true;
    this.loading = forkJoin({
      rules: this.be.getAllRules(),
      functions: this.be.getAllFunctions(),
      connections: this.be.GetAllConnections(),
      // Behaviours are part of the service code, they do not change while it runs.
      behaviours: this.Behaviours.length ? of(this.Behaviours) : this.be.GetAllBehaviours(),
      // Only shown next to the pins, a service that cannot give them must not keep the board from loading.
      values: this.be.getOutputValues().pipe(catchError(() => of([] as OutputValue[]))),
    }).subscribe({
      next: result => {
        // Something was changed while the board was loading, the answer may not hold it yet.
        if (startedAt != this.revision) {
          this.Reload();
          return;
        }

        this.SetBehaviours(result.behaviours);
        this.Rules = result.rules
          .map(rule => this.BuildRule(rule))
          .filter((rule): rule is AutomatizationBase => rule !== undefined);
        this.Functions = result.functions;
        this.Connections = result.connections;
        this.SetOutputValues(result.values);
        this.loaded = true;
        this.isLoading = false;
        this.loadError = undefined;

        this.RefreshLevel();
      },
      error: err => {
        console.error(JSON.stringify(err));
        this.isLoading = false;
        this.loadError = this.DescribeLoadError(err);
      },
    });
  }

  private DescribeLoadError(err: any): string {
    const url = err?.url ? ` (${err.url})` : '';

    // Nothing answered at all - the service is not running or cannot be reached.
    if (err?.status === 0) {
      return `The automatization service does not answer${url}. Check that it is running.`;
    }

    const reason = [err?.status, err?.statusText].filter(part => part).join(' ') || err?.message || 'unknown error';
    return `The automatization board could not be loaded: ${reason}${url}`;
  }

  /** Opens a function, or the top level board when nothing is given. */
  OpenFunction(functionId?: string) {
    this.currentFunctionId = functionId;
    this.RefreshLevel();
  }

  get currentFunction(): FunctionModel | undefined {
    return this.Functions.find(x => x.id == this.currentFunctionId);
  }

  /** Function holding the one that is open, used by "move one level up". */
  get parentFunctionId(): string | undefined {
    return this.currentFunction?.parentFunctionId;
  }

  behaviourName(behaviourId: string): string {
    return this.behaviourNames.get(behaviourId) ?? '';
  }

  RefreshLevel() {
    // A function that was open and is gone now would leave the board empty with no way back.
    if (this.currentFunctionId && !this.Functions.some(x => x.id == this.currentFunctionId)) {
      this.currentFunctionId = undefined;
    }

    this.visibleRules = this.Rules.filter(rule => (rule.functionId ?? undefined) == this.currentFunctionId);
    this.visibleFunctions = this.Functions.filter(fn => (fn.parentFunctionId ?? undefined) == this.currentFunctionId);
    this.visiblePoints = this.CollectVisiblePoints();
    this.breadcrumb = this.BuildBreadcrumb();

    this.boardChanged?.();
  }

  private CollectVisiblePoints(): Set<string> {
    const ids = new Set<string>();

    this.visibleRules.forEach(rule => {
      rule.inputs.forEach(input => ids.add(input.id));
      rule.outputs.forEach(output => ids.add(output.id));
    });

    this.visibleFunctions.forEach(fn => {
      fn.inputPorts.forEach(port => ids.add(port.pointId));
      fn.outputPorts.forEach(port => ids.add(port.pointId));
    });

    return ids;
  }

  private BuildBreadcrumb(): FunctionModel[] {
    const path: FunctionModel[] = [];
    let current = this.currentFunction;

    // A function cannot hold itself, the counter is only a guard against broken data.
    while (current && path.length < 50) {
      path.unshift(current);
      current = this.Functions.find(x => x.id == current!.parentFunctionId);
    }

    return path;
  }

  private SetBehaviours(behaviours: BehaviourMenuItem[]) {
    this.Behaviours = behaviours;
    this.SupportedBehaviours = behaviours.filter(behaviour => !behaviour.isInternal);
    this.behaviourNames = new Map(behaviours.map(behaviour => [behaviour.id, behaviour.name]));
  }

  private BuildRule(rule: RuleModel): AutomatizationBase | undefined {
    var createdRule = (this.RuleFactoryCreateRuleBasedOnBehaviourId(rule.behaviourId, rule.id, rule.propertyJson, rule.name, rule.description));
    if (createdRule) {
      createdRule.dragPosition = { x: rule.x, y: rule.y };
      createdRule.functionId = rule.functionId ?? undefined;
      createdRule.outputs = [...rule.outputs].sort((a, b) => a.index - b.index);
      createdRule.inputs = [...rule.inputs].sort((a, b) => a.index - b.index);
      this.PlaceRule(createdRule);
    }

    return createdRule;
  }

  /** Adds the rule to the cache, or brings the one already there up to date. */
  private UpsertRule(model: RuleModel) {
    const existing = this.Rules.find(x => x.id == model.id);

    if (existing) {
      this.ApplyServerRule(existing, model);
      return;
    }

    const rule = this.BuildRule(model);
    if (rule) {
      this.Rules.push(rule);
    }
  }

  /**
   * Takes over what the server derived from the settings of a rule - its name, description and the
   * parameters it completed. The position stays, the box may have been moved since.
   */
  private ApplyServerRule(rule: AutomatizationBase, model: RuleModel) {
    rule.name = model.name;
    rule.description = model.description;
    rule.functionId = model.functionId ?? undefined;
    rule.setParametersJson(model.propertyJson);
    rule.outputs = [...model.outputs].sort((a, b) => a.index - b.index);
    rule.inputs = [...model.inputs].sort((a, b) => a.index - b.index);
  }

  CreateInputNode(ruleId: string, type: number, index: number){
    this.revision++;
    this.be.addInputNode({ruleId: ruleId, inputType: type, index: index}).subscribe(x => {
      this.revision++;
      this.Rules.find(x => x.id == ruleId)?.inputs.push({id: x, index: index, type: type});
      this.RefreshLevel();
     });
  }

  CreateOutputNode(ruleId: string, index: number){
    this.revision++;
    this.be.addOutputNode({ruleId: ruleId, index: index}).subscribe(x => {
      this.revision++;
      this.Rules.find(x => x.id == ruleId)?.outputs.push({id: x, index: index});
      this.RefreshLevel();
     });
  }

  PlaceRule(rule: AutomatizationBase) {
    if (rule.dragPosition.x == 0 && rule.dragPosition.y == 0) {
      var ypos = 150;
      var xpos = 150;
      rule.dragPosition = { x: xpos, y: ypos };
    }
    rule.drawingPos = {x: rule.dragPosition.x -110, y: rule.dragPosition.y -75};
  }

  /** Creates a rule on the level the board currently shows. */
  createRule(selectedRuleId: string) {
    this.revision++;
    this.be.createRule(selectedRuleId, this.currentFunctionId).subscribe(rule => {
      this.revision++;
      this.UpsertRule(rule);
      this.RefreshLevel();
    });
  }

  /** Only stores where the box is, nothing on the board depends on it. */
  saveRulePosition(rule: AutomatizationBase) {
    const model: EditRule = { id: rule.id, x: rule.dragPosition.x, y: rule.dragPosition.y, behaviourId: rule.behaviorId, parameters: rule.getParametersJSon() };

    // A reload answered before the position landed would put the box back where it was.
    this.revision++;
    this.be.saveRule(model).subscribe(() => this.revision++);
  }

  /** Stores the settings of a rule and shows what the server made of them, without reloading the board. */
  saveRuleSettings(rule: AutomatizationBase) {
    const model: EditRule = { id: rule.id, x: Number(rule.dragPosition.x) || 0, y: Number(rule.dragPosition.y) || 0, behaviourId: rule.behaviorId, parameters: rule.getParametersJSon() };

    this.revision++;
    this.be.saveRule(model).pipe(switchMap(() => this.be.getRule(rule.id))).subscribe(updated => {
      this.revision++;
      if (updated) {
        this.UpsertRule(updated);
        this.RefreshLevel();
      }
    });
  }

  /** The server adds the connection, or takes it away when it is there already. */
  toggleConnection(source: string, destination: string): Observable<void> {
    this.revision++;
    return this.be.setConnection(source, destination).pipe(
      switchMap(() => this.be.GetAllConnections()),
      tap(connections => {
        this.revision++;
        this.Connections = connections;
        this.boardChanged?.();
      }),
      map(() => undefined));
  }

  createFunction(name: string) {
    this.revision++;
    this.be.createFunction({ name: name, parentFunctionId: this.currentFunctionId }).subscribe(fn => {
      this.revision++;
      this.Functions = [...this.Functions.filter(x => x.id != fn.id), { ...fn, inputPorts: fn.inputPorts ?? [], outputPorts: fn.outputPorts ?? [] }];
      this.RefreshLevel();
    });
  }

  /** A function goes with everything inside it, nested functions, rules and their connections alike. */
  removeFunction(functionId: string) {
    this.revision++;
    this.be.removeFunction(functionId).subscribe(() => this.Reload());
  }

  /** Same rules as the server: an empty name keeps the old one. */
  functionSaved(functionId: string, model: EditFunction) {
    const fn = this.Functions.find(x => x.id == functionId);

    if (fn) {
      this.revision++;
      if (model.name?.trim()) {
        fn.name = model.name.trim();
      }
      fn.description = model.description;
      this.RefreshLevel();
    }
  }

  addFunctionPort(functionId: string, direction: number, type: number, name: string) {
    this.revision++;
    this.be.addFunctionPort(functionId, { direction: direction, type: type, name: name }).subscribe(rule => {
      this.revision++;
      this.UpsertRule(rule);
      // The pins of the function are worked out by the server from its port rules.
      this.ReloadFunctions();
    });
  }

  moveRuleToFunction(ruleId: string, functionId?: string) {
    this.revision++;
    this.be.moveRuleToFunction(ruleId, { functionId: functionId }).subscribe(() => {
      this.revision++;
      const rule = this.Rules.find(x => x.id == ruleId);

      if (rule) {
        rule.functionId = functionId;
      }

      this.RefreshLevel();

      // A port rule moved elsewhere changes the pins of both functions.
      if (rule instanceof PortRule) {
        this.ReloadFunctions();
      }
    });
  }

  moveFunctionToParent(functionId: string, parentFunctionId?: string) {
    this.revision++;
    this.be.moveFunctionToParent(functionId, { functionId: parentFunctionId }).subscribe(() => {
      this.revision++;
      const fn = this.Functions.find(x => x.id == functionId);

      if (fn) {
        fn.parentFunctionId = parentFunctionId;
      }

      this.RefreshLevel();
    });
  }

  private ReloadFunctions() {
    this.revision++;
    this.be.getAllFunctions().subscribe(functions => {
      this.revision++;
      this.Functions = functions;
      this.RefreshLevel();
    });
  }

  /** Reads what the outputs hold now, after real events have come in. */
  refreshOutputValues() {
    this.be.getOutputValues().subscribe(values => this.SetOutputValues(values));
  }

  /**
   * Sends a value into a block, everything connected behind it reacts for real. The board then shows
   * the new values and marks the outputs the value went through.
   */
  sendTestValue(ruleId: string, value: TestValue): Observable<TestValueResult> {
    return this.be.sendTestValue(ruleId, value).pipe(tap(result => {
      this.SetOutputValues(result.values);
      this.reachedOutputs = new Set(result.reached);
    }));
  }

  outputValue(outputId: string): OutputValue | undefined {
    return this.outputValues.get(outputId);
  }

  wasReached(outputId: string): boolean {
    return this.reachedOutputs.has(outputId);
  }

  private SetOutputValues(values: OutputValue[]) {
    this.outputValues = new Map(values.map(value => [value.outputId, value]));
    this.reachedOutputs = new Set<string>();
  }

  getRuleByID(id: string): AutomatizationBase | undefined {
    return this.Rules.find((x) => x.id == id);
  }

  RuleFactoryCreateRuleBasedOnBehaviourId(behaviourId: string, id: string, parametersJson: string, name: string, description: string): AutomatizationBase | undefined
  {
    switch(behaviourId) {
    case "24ff4530-887b-48d1-a4fa-38cc83925797": return new ValueInitRule(id, behaviourId,parametersJson, {Name: "Unknown", SourceSensorId: "", Event: "all"}, name, description);
    case "d274c7f0-211e-413a-8689-f2543dbfc818": return new ChangeDestinationRule(id, behaviourId, parametersJson, {DestinationId:"", Name:"Unknown"}, name , description);
    case "24ff4530-887b-48d1-a4fa-38cc83925798": return new UserInputRule(id, behaviourId, parametersJson, {SourceActuatorId: "", Name: "Unknown"}, name, description);
    case "3dff4530-887b-48d1-a4fa-38cc8392469a": return new SetTimeRule(id, behaviourId, parametersJson, {TimeSet: "", Name: "Unknown", Days: "Mo,Tu,We,Th,Fr,Sa,Su"}, name, description);
    case "8c173ffc-7243-4675-9a0d-28c2ce19a18f": return new SetValueRule(id, behaviourId, parametersJson, {NumericValue:-1, StringValue:"", Unit:""}, name, description);
    case "62d50548-fff0-44c4-8bf3-b592042b1c2b": return new DecisionRule(id, behaviourId, parametersJson, {Rule:"="}, name, description);
    case "28ff4530-887b-48d1-a4fa-38dc839257a4": return new AndRule(id, behaviourId, parametersJson, {}, name, description);
    case "768fe726-caff-4120-a7f1-3d4c3c6817ac": return new DelayRule(id, behaviourId, parametersJson, {Delay: "00:00:10"}, name, description);
    case "dbb05c98-9112-460f-be89-7fe399cb5a58": return new HttpCallRule(id, behaviourId, parametersJson, {Http: ""}, name, description);
    // Ports carry a signal across the border of a function, their only option is the pin label.
    case "b7e6f0c2-4d1a-4a3e-9f2b-6d5c4b3a2101":
    case "b7e6f0c2-4d1a-4a3e-9f2b-6d5c4b3a2102": return new PortRule(id, behaviourId, parametersJson, {Name: name}, name, description);
    default: return;
    }
  }
}
