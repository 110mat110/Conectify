import { Component, ElementRef, HostBinding, NgZone, OnDestroy, OnInit, ViewChild, ChangeDetectionStrategy } from '@angular/core';
import { MessagesService } from '../messages.service';
import { AutomatizationBase } from 'src/models/automatizationComponent';
import { CdkDragEnd, CdkDragMove, CdkDragStart } from '@angular/cdk/drag-drop';
import { BefetchAutomatizationService } from '../befetch-automatization.service';
import { RuleProviderService } from '../rule-provider.service';
import { BehaviourMenuItem } from 'src/models/Automatization/BehaviourMenuItem';
import { FunctionModel, FunctionPortDirection } from 'src/models/Automatization/FunctionModel';
import { MatButton } from '@angular/material/button';
import LeaderLine from 'leader-line-new';

/** A line on the board, with the pins it was drawn between - a pin rendered anew needs a new line. */
interface DrawnLine {
  line: LeaderLine;
  source: HTMLElement;
  destination: HTMLElement;
}

@Component({
    selector: 'app-automatization',
    templateUrl: './automatization.component.html',
    styleUrls: ['./automatization.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})

export class AutomatizationComponent implements OnInit, OnDestroy {

  /** Stored position of a box is its middle, drawn position its top left corner. */
  private static readonly boxCentre = { x: 110, y: 75 };
  private static readonly boxSize = { width: 200, height: 150 };
  /** Free room kept right of and below the furthest box, so there is always somewhere to drag to. */
  private static readonly canvasMargin = 400;
  /** How close to the edge of the window a dragged box starts scrolling the page. */
  private static readonly scrollEdge = 60;
  /** Side padding of the page, keep in sync with :host in the css. */
  private static readonly pagePadding = 16;
  /** Time spent drawing lines in one frame, the rest follows in the next ones so the page stays responsive. */
  private static readonly lineBudgetMs = 12;
  /** How long to wait for the pins of a line to be rendered before giving up on it. */
  private static readonly pinRetries = 15;
  private static readonly pinRetryMs = 200;

  selectedRuleId: string = "";
  newFunctionName: string = "";
  newInputName: string = "";
  newPortName: string = "";
  newPortType: number = 2;
  @ViewChild('canvas') canvas?: ElementRef<HTMLElement>;
  /** How far the box being dragged has reached, the canvas grows to it while dragging. */
  private dragReach = { x: 0, y: 0 };
  private lastPointer?: { x: number, y: number };
  private autoScrollSpeed = { x: 0, y: 0 };
  private autoScrollFrame?: number;
  private panFrom?: { x: number, y: number };
  private readonly onResize = () => this.ReDrawConnections();
  constructor(public messenger: MessagesService, public ruleService: RuleProviderService, public be: BefetchAutomatizationService, private zone: NgZone) { }
  source?: string;
  destination?: string;

  /** Rendered pins by the id of their point, the ends of the lines. */
  private pins = new Map<string, HTMLElement>();
  /** Lines on the board by `source>destination`, only what changed is drawn again. */
  private lines = new Map<string, DrawnLine>();
  /** Lines of the box being dragged, the only ones that move with it. */
  private draggedLines: LeaderLine[] = [];
  /** Connections of a rule that lead to a box on another level, by rule id. */
  private externalCounts = new Map<string, number>();
  private syncFrame?: number;
  private syncRetry?: ReturnType<typeof setTimeout>;
  private syncAttempts = 0;
  private repositionPending = false;

  /** What the "new rule" menu offers. */
  get supportedRules(): BehaviourMenuItem[] {
    return this.ruleService.SupportedBehaviours;
  }

  ngOnInit(): void {
    this.ruleService.boardChanged = () => this.OnBoardChanged();
    this.ruleService.ensureLoaded();

    // Nothing on the page depends on the size of the window, only the lines have to follow it.
    this.zone.runOutsideAngular(() => window.addEventListener('resize', this.onResize));
  }

  createRule() {
    if (this.selectedRuleId != "") {
      this.ruleService.createRule(this.selectedRuleId);
    }
  }

  createFunction() {
    const name = this.newFunctionName.trim();
    if (name.length > 0) {
      this.ruleService.createFunction(name);
      this.newFunctionName = "";
    }
  }

  addPort(direction: FunctionPortDirection) {
    const functionId = this.ruleService.currentFunctionId;
    const name = this.newPortName.trim();

    if (functionId && name.length > 0) {
      this.ruleService.addFunctionPort(functionId, direction, this.newPortType, name);
      this.newPortName = "";
    }
  }

  get portDirections() {
    return FunctionPortDirection;
  }

  OpenFunction(functionId?: string) {
    this.CancelConnection();
    this.ruleService.OpenFunction(functionId);
  }

  /** The canvas has no fixed size - it is as big as it needs to be to hold every box, plus room to drag further. */
  get canvasWidth(): number {
    return Math.max(this.furthestBox(pos => pos.x) + AutomatizationComponent.boxSize.width + AutomatizationComponent.canvasMargin, this.dragReach.x);
  }

  /** The page is as wide as the canvas, so the header can stay in view when it is scrolled sideways. */
  @HostBinding('style.width.px')
  get pageWidth(): number {
    return this.canvasWidth + AutomatizationComponent.pagePadding * 2;
  }

  get canvasHeight(): number {
    return Math.max(700, this.furthestBox(pos => pos.y) + AutomatizationComponent.boxSize.height + AutomatizationComponent.canvasMargin, this.dragReach.y);
  }

  private furthestBox(coordinate: (pos: { x: number, y: number }) => number): number {
    let max = 0;

    for (const rule of this.ruleService.visibleRules) {
      max = Math.max(max, coordinate(rule.drawingPos ?? { x: 0, y: 0 }));
    }

    for (const fn of this.ruleService.visibleFunctions) {
      max = Math.max(max, coordinate(this.functionDrawingPos(fn)));
    }

    return max;
  }

  /** Functions are placed the same way as rules, the stored position is the middle of the box. */
  functionDrawingPos(fn: FunctionModel): { x: number, y: number } {
    const x = fn.x == 0 && fn.y == 0 ? 400 : fn.x;
    const y = fn.x == 0 && fn.y == 0 ? 150 : fn.y;

    return { x: x - AutomatizationComponent.boxCentre.x, y: y - AutomatizationComponent.boxCentre.y };
  }

  /**
   * Where the dragged box was dropped, as its top left corner within the canvas. Measured against the canvas, not the
   * page, so the box stays exactly where it was dropped after a reload whatever is above the canvas.
   */
  private dropPosition(event: CdkDragEnd): { x: number, y: number } {
    const box = event.source.element.nativeElement.getBoundingClientRect();
    const canvas = this.canvas!.nativeElement;
    const canvasRect = canvas.getBoundingClientRect();

    // Nothing can be placed above or left of the canvas, everything else is free.
    return {
      x: Math.max(0, Math.round(box.left - canvasRect.left - canvas.clientLeft)),
      y: Math.max(0, Math.round(box.top - canvasRect.top - canvas.clientTop)),
    };
  }

  /** Only the lines of the dragged box move, finding them once keeps every step of the drag cheap. */
  onDragStarted(event: CdkDragStart) {
    const box = event.source.element.nativeElement;

    this.draggedLines = [...this.lines.values()]
      .filter(drawn => box.contains(drawn.source) || box.contains(drawn.destination))
      .map(drawn => drawn.line);
  }

  onDragMoved(event: CdkDragMove) {
    this.lastPointer = event.pointerPosition;
    this.growCanvasToPointer();

    const edge = AutomatizationComponent.scrollEdge;
    const speed = (position: number, size: number) =>
      position < edge ? -Math.ceil((edge - position) / 3) :
      position > size - edge ? Math.ceil((position - (size - edge)) / 3) : 0;
    this.autoScrollSpeed = { x: speed(event.pointerPosition.x, window.innerWidth), y: speed(event.pointerPosition.y, window.innerHeight) };

    if ((this.autoScrollSpeed.x || this.autoScrollSpeed.y) && this.autoScrollFrame === undefined) {
      this.autoScrollFrame = requestAnimationFrame(() => this.autoScrollStep());
    }

    this.PositionDraggedLines();
  }

  private growCanvasToPointer() {
    if (!this.lastPointer || !this.canvas) return;

    const canvasRect = this.canvas.nativeElement.getBoundingClientRect();
    this.dragReach = {
      x: Math.max(this.dragReach.x, this.lastPointer.x - canvasRect.left + AutomatizationComponent.canvasMargin),
      y: Math.max(this.dragReach.y, this.lastPointer.y - canvasRect.top + AutomatizationComponent.canvasMargin),
    };
  }

  /** Keeps scrolling while a dragged box is held at the edge of the window, even when the mouse does not move. */
  private autoScrollStep() {
    this.autoScrollFrame = undefined;
    if (!this.autoScrollSpeed.x && !this.autoScrollSpeed.y) return;

    window.scrollBy(this.autoScrollSpeed.x, this.autoScrollSpeed.y);
    this.growCanvasToPointer();
    this.PositionDraggedLines();
    this.autoScrollFrame = requestAnimationFrame(() => this.autoScrollStep());
  }

  private stopDragging() {
    this.autoScrollSpeed = { x: 0, y: 0 };
    if (this.autoScrollFrame !== undefined) {
      cancelAnimationFrame(this.autoScrollFrame);
      this.autoScrollFrame = undefined;
    }
    this.lastPointer = undefined;
    this.dragReach = { x: 0, y: 0 };
  }

  /** Dragging the empty background with the mouse moves the view. Touch scrolls natively. */
  onCanvasPointerDown(event: PointerEvent) {
    if (event.pointerType !== 'mouse' || event.button !== 0 || event.target !== event.currentTarget) return;

    this.panFrom = { x: event.clientX, y: event.clientY };
    (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId);
    event.preventDefault();
  }

  onCanvasPointerMove(event: PointerEvent) {
    if (!this.panFrom) return;

    window.scrollBy(this.panFrom.x - event.clientX, this.panFrom.y - event.clientY);
    this.panFrom = { x: event.clientX, y: event.clientY };
  }

  onCanvasPointerUp() {
    this.panFrom = undefined;
  }

  get panning(): boolean {
    return this.panFrom !== undefined;
  }

  handleButtonGenerated(event: { elementRef: MatButton; id: string }): void {
    this.pins.set(event.id, event.elementRef._elementRef.nativeElement);
    // A pin rendered later than its box, or anew, may be the missing end of a line.
    this.ScheduleSync();
  }

  dragEnd(event: CdkDragEnd, rule: AutomatizationBase) {
    const position = this.dropPosition(event);
    this.stopDragging();
    // The box is moved to the drop position itself instead of keeping the drag offset on top of the old one.
    rule.drawingPos = position;
    rule.dragPosition = { x: position.x + AutomatizationComponent.boxCentre.x, y: position.y + AutomatizationComponent.boxCentre.y };
    event.source.reset();
    this.ruleService.saveRulePosition(rule);
    this.FinishDrag();
  }

  functionDragEnd(event: CdkDragEnd, fn: FunctionModel) {
    const position = this.dropPosition(event);
    this.stopDragging();
    fn.x = position.x + AutomatizationComponent.boxCentre.x;
    fn.y = position.y + AutomatizationComponent.boxCentre.y;
    event.source.reset();

    this.be.saveFunction(fn.id, { name: fn.name, description: fn.description, x: fn.x, y: fn.y }).subscribe();
    this.FinishDrag();
  }

  /** The box lands on its new place once the page rendered it, its lines follow it there. */
  private FinishDrag() {
    const lines = this.draggedLines;
    this.draggedLines = [];

    this.AfterRender(() => this.PositionLines(lines));
  }

  private PositionDraggedLines() {
    if (this.draggedLines.length) {
      this.zone.runOutsideAngular(() => this.PositionLines(this.draggedLines));
    }
  }

  /** A line can be taken down by a sync in the meantime, and a removed line throws when it is positioned. */
  private PositionLines(lines: LeaderLine[]) {
    const current = new Set<LeaderLine>();
    this.lines.forEach(drawn => current.add(drawn.line));

    lines.forEach(line => {
      if (current.has(line)) {
        line.position();
      }
    });
  }

  SourceClick(source: string) {
    this.source = source;
  }

  DestinationClick(dest: string) {
    this.destination = dest;
    this.SetConnection();
  }

  CancelConnection() {
    this.source = undefined;
    this.destination = undefined;
  }

  SetConnection() {
    this.messenger.addMessage("Set connection");

    if (this.source && this.destination) {
      this.ruleService.toggleConnection(this.source, this.destination).subscribe(() => this.CancelConnection());
    }
  }

  /** Moves every line to where its pins are now, for when boxes changed their size or place. */
  ReDrawConnections(){
    this.AfterRender(() => this.lines.forEach(drawn => drawn.line.position()));
  }

  /** Connections of the rule that lead to a box on another level and cannot be drawn here. */
  ExternalConnectionCount(rule: AutomatizationBase): number {
    return this.externalCounts.get(rule.id) ?? 0;
  }

  behaviourName(behaviourId: string): string {
    return this.ruleService.behaviourName(behaviourId);
  }

  private OnBoardChanged(): void {
    this.externalCounts = this.CountExternalConnections();
    this.ScheduleSync(true);
  }

  /**
   * Counted once for every change of the board, not for every box on every change detection - that used
   * to walk all connections once per box many times a second.
   */
  private CountExternalConnections(): Map<string, number> {
    const owners = new Map<string, string>();

    this.ruleService.visibleRules.forEach(rule => {
      rule.inputs.forEach(input => owners.set(input.id, rule.id));
      rule.outputs.forEach(output => owners.set(output.id, rule.id));
    });

    const visible = this.ruleService.visiblePoints;
    const counts = new Map<string, number>();
    const count = (ruleId: string) => counts.set(ruleId, (counts.get(ruleId) ?? 0) + 1);

    this.ruleService.Connections.forEach(connection => {
      const sourceOwner = owners.get(connection.sourceId);
      const destinationOwner = owners.get(connection.destinationId);

      if (sourceOwner && !visible.has(connection.destinationId)) {
        count(sourceOwner);
      }

      if (destinationOwner && !visible.has(connection.sourceId)) {
        count(destinationOwner);
      }
    });

    return counts;
  }

  /** Runs once the page rendered what just changed, outside Angular so nothing is checked again for it. */
  private AfterRender(action: () => void) {
    this.zone.runOutsideAngular(() => requestAnimationFrame(action));
  }

  /** Many changes in a row are brought to the lines in a single pass. */
  private ScheduleSync(reposition: boolean = false) {
    this.repositionPending ||= reposition;
    this.syncAttempts = 0;

    if (this.syncRetry !== undefined) {
      clearTimeout(this.syncRetry);
      this.syncRetry = undefined;
    }

    if (this.syncFrame === undefined) {
      this.zone.runOutsideAngular(() => this.syncFrame = requestAnimationFrame(() => this.SyncLines()));
    }
  }

  /**
   * Brings the lines up to date with the connections of the open level: a line that is no longer wanted
   * is removed and a missing one drawn, the rest stays as it is. Drawing a line is expensive, so this
   * runs outside Angular - the animated dash of a line would otherwise run change detection of the whole
   * page in every frame - and spreads a lot of new lines over several frames.
   */
  private SyncLines() {
    this.syncFrame = undefined;
    this.syncRetry = undefined;
    const started = performance.now();
    const visible = this.ruleService.visiblePoints;

    // Boxes that left the board took their pins with them.
    this.pins.forEach((element, id) => {
      if (!element.isConnected) {
        this.pins.delete(id);
      }
    });

    const wanted = new Map<string, { sourceId: string, destinationId: string }>();
    this.ruleService.Connections.forEach(connection => {
      if (visible.has(connection.sourceId) && visible.has(connection.destinationId)) {
        wanted.set(connection.sourceId + '>' + connection.destinationId, connection);
      }
    });

    this.lines.forEach((drawn, key) => {
      const connection = wanted.get(key);

      if (!connection || this.pins.get(connection.sourceId) !== drawn.source || this.pins.get(connection.destinationId) !== drawn.destination) {
        drawn.line.remove();
        this.lines.delete(key);
      }
    });

    if (this.repositionPending) {
      this.repositionPending = false;
      this.lines.forEach(drawn => drawn.line.position());
    }

    let missingPins = false;

    for (const [key, connection] of wanted) {
      if (this.lines.has(key)) {
        continue;
      }

      const source = this.pins.get(connection.sourceId);
      const destination = this.pins.get(connection.destinationId);

      if (!source || !destination) {
        missingPins = true;
        continue;
      }

      if (performance.now() - started > AutomatizationComponent.lineBudgetMs) {
        this.syncFrame = requestAnimationFrame(() => this.SyncLines());
        return;
      }

      this.lines.set(key, { line: this.CreateLine(source, destination), source, destination });
    }

    // The boxes of a level that was just opened may not be rendered yet.
    if (missingPins && this.syncAttempts++ < AutomatizationComponent.pinRetries) {
      this.syncRetry = setTimeout(() => this.SyncLines(), AutomatizationComponent.pinRetryMs);
    }
  }

  private CreateLine(source: HTMLElement, destination: HTMLElement): LeaderLine {
    return new LeaderLine(
      source,
      destination,
      {
        color: '#3a86ff',
        size: 2.5,
        startSocket: 'right',
        endSocket: 'left',
        path: 'fluid', // Options: 'straight', 'arc', 'fluid', 'magnet', 'grid'
        startPlug: 'behind',
        endPlug: 'arrow3',
        startPlugSize: 1,
        endPlugSize: 1.5,
        // Runs from the colour of an output pin to the colour of an input pin.
        startPlugColor: '#4fc3f7',
        endPlugColor: '#3a86ff',
        gradient: true,
        outlineColor: '#0a0a0a',
        outline: true,
        outlineSize: 0.15,
        // No drop shadow: it is an SVG blur filter, painted again for every line in every frame of the dash animation.
        dash: {animation: true} // Animated dashed line
      }
    );
  };

  AddCustomInput() {
    const name = this.newInputName.trim();
    if (name.length == 0) return;

    // Only once it exists on the server is there something to load.
    this.be.createActuator({ actuatorName: name, functionId: this.ruleService.currentFunctionId })
      .subscribe(() => this.ruleService.Reload());
    this.newInputName = "";
  }

  ngOnDestroy(): void {
    this.stopDragging();

    if (this.syncFrame !== undefined) {
      cancelAnimationFrame(this.syncFrame);
    }

    if (this.syncRetry !== undefined) {
      clearTimeout(this.syncRetry);
    }

    this.lines.forEach(drawn => drawn.line.remove());
    this.lines.clear();
    this.pins.clear();
    this.ruleService.boardChanged = undefined;
    window.removeEventListener('resize', this.onResize);
  }
}
