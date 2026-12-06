import { AfterViewInit, Component, ElementRef, EventEmitter, Input, OnInit, Output, QueryList, ViewChildren, ChangeDetectionStrategy } from '@angular/core';
import { AutomatizationBase, InputApiModel, OutputApiModel } from 'src/models/automatizationComponent';
import { AutomatizationComponent } from '../automatization/automatization.component';
import { BefetchAutomatizationService } from '../befetch-automatization.service';
import { MessagesService } from '../messages.service';
import { MatDialog } from '@angular/material/dialog';
import { AutomatizationEditComponent } from '../automatization-edit/automatization-edit.component';
import { MatButton } from '@angular/material/button';
import { FunctionModel } from 'src/models/Automatization/FunctionModel';
import { formatOutputValue } from 'src/models/Automatization/TestValue';
import { AutomatizationTestComponent } from '../automatization-test/automatization-test.component';

@Component({
    selector: 'app-automatization-component',
    templateUrl: './automatization-component.component.html',
    styleUrls: ['./automatization-component.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class AutomatizationComponentComponent implements OnInit, AfterViewInit {

  @Input() Rule?: AutomatizationBase;
  @Input() Cage?: AutomatizationComponent;
  @ViewChildren('buttonRef') buttonRefs!: QueryList<MatButton>;
  @ViewChildren('outputRef') outputRefs!: QueryList<MatButton>;

  @Output() buttonGenerated = new EventEmitter<{ elementRef: MatButton; id: string }>();
  inputMapping: { [key: number]: string } = {
    0: 'P',
    1: 'T',
    2: 'V'
  };
  typeNames: { [key: number]: string } = {
    0: 'Parameter',
    1: 'Trigger',
    2: 'Value'
  };

  constructor(public messenger: MessagesService, public be: BefetchAutomatizationService, private dialog: MatDialog) { }

  ngOnInit(): void {

  }

  /** Name of the behaviour, taken from the list the page already loaded. */
  get Kind(): string {
    return this.Rule && this.Cage ? this.Cage.behaviourName(this.Rule.behaviorId) : '';
  }

  /** True while one of the outputs of this rule waits for a target input. */
  get hasArmedOutput(): boolean {
    return this.Rule?.outputs.some(output => output.id == this.Cage?.source) ?? false;
  }

  IsArmed(outputId: string): boolean {
    return this.Cage?.source == outputId;
  }

  TypeName(type: number): string {
    return this.typeNames[type] ?? 'Input';
  }

  /** Only a trigger input starts a block, the others are just read when it runs - an easy one to miss when wiring. */
  InputTooltip(type: number): string {
    return type == 1
      ? 'Trigger input - a value arriving here runs the block'
      : `${this.TypeName(type)} input - only read when the block runs, it does not start it`;
  }

  OutputTooltip(outputId: string): string {
    const value = this.Cage?.ruleService.outputValue(outputId);
    const hint = 'Output - click it, then click an input';

    return value ? `Last value ${formatOutputValue(value)} at ${new Date(value.timeCreated).toLocaleTimeString()}. ${hint}` : hint;
  }

  /** Last values of the outputs, "O0 21.5 °C", as the automatization service holds them. */
  get OutputValues(): string {
    const service = this.Cage?.ruleService;

    if (!this.Rule || !service) {
      return '';
    }

    return this.Rule.outputs
      .map(output => {
        const value = service.outputValue(output.id);
        return value ? `O${output.index} ${formatOutputValue(value)}` : '';
      })
      .filter(text => text.length > 0)
      .join(' · ');
  }

  WasReached(outputId: string): boolean {
    return this.Cage?.ruleService.wasReached(outputId) ?? false;
  }

  /** True when the last test value went through this block. */
  get Reached(): boolean {
    return this.Rule?.outputs.some(output => this.WasReached(output.id)) ?? false;
  }

  public testClick() {
    this.dialog.open(AutomatizationTestComponent, {
      width: '460px',
      data: { rule: this.Rule }
    });
  }

  /** Connections of this rule that lead to a block on another level and cannot be drawn here. */
  get ExternalConnections(): number {
    return this.Rule && this.Cage ? this.Cage.ExternalConnectionCount(this.Rule) : 0;
  }

  /** Functions standing on the same level, those are where the rule can be moved into. */
  get MoveTargets(): FunctionModel[] {
    return this.Cage?.ruleService.visibleFunctions ?? [];
  }

  get ParentName(): string {
    const parentId = this.Cage?.ruleService.parentFunctionId;
    const parent = this.Cage?.ruleService.Functions.find(x => x.id == parentId);

    return parent ? `Move to ${parent.name}` : 'Move to the top level board';
  }

  MoveTo(functionId: string): void {
    if (this.Rule) {
      this.Cage?.ruleService.moveRuleToFunction(this.Rule.id, functionId);
    }
  }

  MoveOut(): void {
    if (this.Rule) {
      this.Cage?.ruleService.moveRuleToFunction(this.Rule.id, this.Cage?.ruleService.parentFunctionId);
    }
  }

  ngAfterViewInit(): void {
    // Detect changes when buttons are rendered
    this.buttonRefs.changes.subscribe((buttons: QueryList<MatButton>) => {
      buttons.forEach((button, index) => {
        const id = this.Rule?.inputs[index]?.id;
        if(id)
        this.buttonGenerated.emit({ elementRef: button, id });
      });
    });

    // Emit already rendered buttons
    this.buttonRefs.forEach((button, index) => {
      const id = this.Rule?.inputs[index]?.id;
      if(id)
      this.buttonGenerated.emit({ elementRef: button, id });
    });

    this.outputRefs.changes.subscribe((buttons: QueryList<MatButton>) => {
      buttons.forEach((button, index) => {
        const id = this.Rule?.outputs[index]?.id;
        if(id)
        this.buttonGenerated.emit({ elementRef: button, id });
      });
    });

    // Emit already rendered buttons
    this.outputRefs.forEach((button, index) => {
      const id = this.Rule?.outputs[index]?.id;
      if(id)
      this.buttonGenerated.emit({ elementRef: button, id });
    });
  }


  SourceClick(id: string){
    if(this.Cage)//&& this.Component instanceof AutomatizationBaseWithTargetGeneric ) //Check this twice!
      this.Cage.SourceClick(id);
  }

  DestinationClick(id: string){
    if(this.Cage)
    this.Cage.DestinationClick(id);
  }

  public editClick(){
    const dialogRef = this.dialog.open(AutomatizationEditComponent, {
      width: '500px', // Adjust width as needed
      data: { rule: this.Rule} // Pass any data to the dialog
    });

    // Only this dialog: afterAllClosed stayed subscribed for good, so every edit added another reload of
    // the rule to every dialog closed afterwards. The saved rule is brought up to date by the dialog itself,
    // here only the lines follow pins that were added and made the box taller.
    dialogRef.afterClosed().subscribe(() => this.Cage?.ReDrawConnections());
  }

  public saveClick(){
    if(this.Rule){
      this.Cage?.ruleService.saveRuleSettings(this.Rule);
    }
  }
}
