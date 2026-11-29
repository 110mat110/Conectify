import { AfterViewInit, Component, ElementRef, EventEmitter, Input, OnInit, Output, QueryList, ViewChildren, ChangeDetectionStrategy } from '@angular/core';
import { AutomatizationBase, InputApiModel, OutputApiModel } from 'src/models/automatizationComponent';
import { AutomatizationComponent } from '../automatization/automatization.component';
import { BefetchAutomatizationService } from '../befetch-automatization.service';
import { MessagesService } from '../messages.service';
import { MatDialog } from '@angular/material/dialog';
import { AutomatizationEditComponent } from '../automatization-edit/automatization-edit.component';
import { EditRule } from 'src/models/Automatization/EditRule';
import { MatButton } from '@angular/material/button';
import { FunctionModel } from 'src/models/Automatization/FunctionModel';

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
    return this.Cage?.allBehaviours.find(x => x.id == this.Rule?.behaviorId)?.name ?? '';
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
        const id = this.Rule?.inputs[index].id;
        if(id)
        this.buttonGenerated.emit({ elementRef: button, id });
      });
    });

    // Emit already rendered buttons
    this.buttonRefs.forEach((button, index) => {
      const id = this.Rule?.inputs[index].id;
      if(id)
      this.buttonGenerated.emit({ elementRef: button, id });
    });

    this.outputRefs.changes.subscribe((buttons: QueryList<MatButton>) => {
      buttons.forEach((button, index) => {
        const id = this.Rule?.outputs[index].id;
        if(id)
        this.buttonGenerated.emit({ elementRef: button, id });
      });
    });

    // Emit already rendered buttons
    this.outputRefs.forEach((button, index) => {
      const id = this.Rule?.outputs[index].id;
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
    this.dialog.open(AutomatizationEditComponent, {
      width: '500px', // Adjust width as needed
      data: { rule: this.Rule} // Pass any data to the dialog
    });
    this.dialog.afterAllClosed.subscribe(() => {
      if (this.Rule?.id) {
        
        // If you need to fully refresh the rule from the backend
        this.be.getRule(this.Rule?.id).subscribe(updatedRule => {
          if (this.Rule && updatedRule) {
            this.Rule.description = updatedRule.description;
            this.Rule.name = updatedRule.name;
            
            // Trigger change detection if needed
            setTimeout(() => {
              if (this.Cage) {
                this.Cage.ReDrawConnections();
              }
            }, 100);
          }
        });
      }
    });
  }

  public saveClick(){
    if(this.Rule){
      let apiModel: EditRule = {id: this.Rule.id, x: Number(this.Rule.dragPosition.x) || 0 , y: Number(this.Rule.dragPosition.y) || 0 , behaviourId: this.Rule.behaviorId, parameters: this.Rule.getParametersJSon() };
      this.be.saveRule(apiModel); 
    }
  }
}
