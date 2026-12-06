import { Component, Inject, OnInit, inject, ChangeDetectionStrategy } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { AutomatizationBase } from 'src/models/automatizationComponent';
import { ValueInitRule } from 'src/models/Automatization/ValueInitRule';
import { TestValueMode } from 'src/models/Automatization/TestValue';
import { RuleProviderService } from '../rule-provider.service';

/**
 * Sends a value into one block to try an automatization out without waiting for the real event. The
 * dialog stays open, so a value can be changed and sent again; the board behind it shows where it went.
 */
@Component({
    selector: 'app-automatization-test',
    templateUrl: './automatization-test.component.html',
    styleUrl: './automatization-test.component.css',
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class AutomatizationTestComponent implements OnInit {
  numericValue: number | null = 1;
  stringValue: string = '';
  unit: string = '';
  type: string = 'Value';

  sending: boolean = false;
  /** What the last test did: why it got stuck, and the blocks the value went through. */
  result?: { error?: string | null, reached: string[] };

  readonly dialogRef = inject(MatDialogRef<AutomatizationTestComponent>);

  constructor(public ruleService: RuleProviderService, @Inject(MAT_DIALOG_DATA) public data: { rule: AutomatizationBase }) { }

  ngOnInit(): void {
    const rule = this.data.rule;

    // ON EVENT only lets the event type it filters on through.
    if (rule instanceof ValueInitRule && rule.behaviour?.Event && rule.behaviour.Event != 'all') {
      this.type = rule.behaviour.Event;
    }

    // Starting from what the block holds now makes a small change the quickest test.
    const last = rule.outputs.map(output => this.ruleService.outputValue(output.id)).find(value => value);
    if (last) {
      this.numericValue = last.numericValue ?? null;
      this.stringValue = last.stringValue ?? '';
      this.unit = last.unit ?? '';
    }
  }

  get modes() {
    return TestValueMode;
  }

  get hasOutputs(): boolean {
    return this.data.rule.outputs.length > 0;
  }

  get blockName(): string {
    return this.Describe(this.data.rule);
  }

  Send(mode: TestValueMode) {
    this.sending = true;
    this.result = undefined;

    this.ruleService.sendTestValue(this.data.rule.id, {
      mode: mode,
      type: this.type,
      numericValue: this.numericValue,
      stringValue: this.stringValue,
      unit: this.unit,
    }).subscribe({
      next: result => {
        this.sending = false;
        this.result = { error: result.error, reached: this.ReachedBlocks(result.reached) };
      },
      error: err => {
        this.sending = false;
        this.result = {
          error: err?.status == 404 ? 'The automatization service does not know this block, reload the page.' : (err?.message ?? 'Sending failed'),
          reached: [],
        };
      },
    });
  }

  Close() {
    this.dialogRef.close();
  }

  /** Blocks whose outputs took the value. */
  private ReachedBlocks(outputIds: string[]): string[] {
    const reached = new Set(outputIds);

    return this.ruleService.Rules
      .filter(rule => rule.outputs.some(output => reached.has(output.id)))
      .map(rule => this.Describe(rule));
  }

  private Describe(rule: AutomatizationBase): string {
    const kind = this.ruleService.behaviourName(rule.behaviorId);

    return rule.name ? `${kind}: ${rule.name}` : kind;
  }
}
