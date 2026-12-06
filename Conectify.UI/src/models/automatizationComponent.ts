export class AutomatizationBase{
    public id: string;

    public dragPosition = {x: 0, y: 0};

    public drawingPos = {x: 0, y: 0};
    public behaviorId: string = "";

    public inputs: InputApiModel[] = [];
    public outputs: OutputApiModel[] = [];

    public triggerOnValue: boolean = false;
    public name: string = "";
    public description: string = "";

    /** Function the rule belongs to, empty for the top level board. */
    public functionId?: string;

    public getParametersJSon(): string {
        return "{}";
    };

    /** Takes over the parameters as the server stored them, rules without parameters ignore them. */
    public setParametersJson(json: string): void {
    };

    constructor(id: string, behaviourId: string, name: string, description: string){
        this.id = id;
        this.behaviorId = behaviourId;
        this.name = name;
        this.description = description;
    }
}

export interface InputApiModel{
    id: string;
    index: number;
    type: number; 
}

export interface OutputApiModel{
    id: string;
    index: number;
}

export class AutomatizationBaseGeneric<T> extends AutomatizationBase{
    public behaviour: T;

    public getParametersJSon(): string {
        return JSON.stringify(this.behaviour);
    };

    public override setParametersJson(json: string): void {
        try {
            let behaviour: T = JSON.parse(json) as T;
            if (behaviour) {
                this.behaviour = behaviour;
            }
        }
        catch (e) {
            console.error(e);
        }
    }

    constructor(id: string, behaviourId: string, json: string, defaultT: T, name:string, description: string){
    super(id, behaviourId, name, description)
        this.behaviour = defaultT;
        this.setParametersJson(json);
    }
}