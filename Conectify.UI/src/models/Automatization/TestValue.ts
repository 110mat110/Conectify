/** Where a test value enters a block. */
export enum TestValueMode {
    /** The block runs as if the value arrived on its trigger input. */
    Run = 0,
    /** The outputs of the block take the value and pass it on, the block itself does not run. */
    Output = 1,
}

export interface TestValue {
    mode: TestValueMode;
    type: string;
    numericValue: number | null;
    stringValue: string;
    unit: string;
}

/** Last value an output holds, the one every input connected to it reads. */
export interface OutputValue {
    outputId: string;
    ruleId: string;
    name: string;
    type: string;
    numericValue?: number | null;
    stringValue: string;
    unit: string;
    timeCreated: number;
}

export interface TestValueResult {
    error?: string | null;
    /** Outputs that took a new value while the test ran - the way the value went. */
    reached: string[];
    values: OutputValue[];
}

/** "21.5 °C", "on", or both when an event carries a number and a text. */
export function formatOutputValue(value: OutputValue): string {
    const numeric = value.numericValue !== null && value.numericValue !== undefined
        ? `${value.numericValue}${value.unit ? ' ' + value.unit : ''}`
        : '';

    return [numeric, value.stringValue ?? ''].filter(part => part.length > 0).join(' / ') || '-';
}
