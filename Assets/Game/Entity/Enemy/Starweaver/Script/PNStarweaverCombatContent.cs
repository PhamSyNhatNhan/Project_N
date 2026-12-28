using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// The Starweaver's registered combat data. While it is Sidus (Docs/StarSidusSkillsPlan.md 4.4) it also casts these two, which need Sidus to begin (`requires`):
//   starweaver_weave_sidus : the volley with faster needles (8 m/s); it pays the ordinary volley's cooldown.
//   starweaver_web (10 s)  : 6 to 8 needles, one every `interval` seconds, each from a place around the target; each goes through people (60%) and leaves a thread, a registered strip blast made at the same moment. When the last has
//                            flown, all threads brighten for `glow` seconds and snap together (120% each). The Starweaver holds them: a cancelled cast drops the whole web.
public static class PNStarweaverCombatContent
{
    public static readonly EveId WeaveSidus=EveId.Parse("project_n:starweaver_weave_sidus"), Web=EveId.Parse("project_n:starweaver_web"), WebAction=EveId.Parse("project_n:starweaver_web_action"),
        FastBolt=EveId.Parse("project_n:starweaver_bolt_sidus"), WebNeedle=EveId.Parse("project_n:starweaver_web_needle"), WebThread=EveId.Parse("project_n:starweaver_web_thread");
    public static readonly EveId Weave=EveId.Parse("project_n:starweaver_weave"), Triangle=EveId.Parse("project_n:starweaver_constellation"), Action=EveId.Parse("project_n:starweaver_cast"), Bolt=EveId.Parse("project_n:starweaver_bolt"), TriangleBlast=EveId.Parse("project_n:starweaver_triangle_blast");
    public static void Register(EveRegistryHub hub)
    {
        var castAction=new PNSkillActionDefinition(Action,typeof(PNStarweaverCastAction),(a,h)=>ValidatePayload(a.Perform,h),PNSkillContextRequirements.Direction|PNSkillContextRequirements.Position);
#if UNITY_5_3_OR_NEWER
        castAction.WithView(PNStarweaverCastView.Create);      // PV6: the picture is a view placed by the run's age on every machine
#endif
        hub.Actions().Register(castAction);
        hub.Instances().Register(new PNBlastDefinition(TriangleBlast,typeof(PNStarweaverTriangleBlast),new JObject(),(token,registry)=>PNBuffContentBatch.Fields(PNBuffContentBatch.Object(token)),ValidateTriangleInput));
        hub.Instances().Register(new PNProjectileDefinition(Bolt,typeof(PNStarweaverProjectile),JObject.Parse(@"{'speed':5,'acceleration':0,'speedMin':0,'speedMax':5,'life':{'mode':'Time','value':1.2},'volume':{'size':[0.10,0.14,0.16]},'environmentMask':['Wall'],'hitLimit':1}"),PNDirectionalSettings.ValidateDefinition,PNDirectionalSettings.ValidateInput));
        // ---- Sidus: the same needles, faster; those of the web fly 12 m, go through people and are stopped by walls ----
        hub.Instances().Register(new PNProjectileDefinition(FastBolt,typeof(PNStarweaverProjectile),JObject.Parse(@"{'speed':8,'acceleration':0,'speedMin':0,'speedMax':8,'life':{'mode':'Time','value':0.9},'volume':{'size':[0.10,0.14,0.16]},'environmentMask':['Wall'],'hitLimit':1}"),PNDirectionalSettings.ValidateDefinition,PNDirectionalSettings.ValidateInput));
        hub.Instances().Register(new PNProjectileDefinition(WebNeedle,typeof(PNStarweaverProjectile),JObject.Parse(@"{'speed':8,'acceleration':0,'speedMin':0,'speedMax':8,'life':{'mode':'Distance','value':12},'volume':{'size':[0.10,0.14,0.16]},'environmentMask':['Wall'],'hitLimit':100}"),PNDirectionalSettings.ValidateDefinition,PNDirectionalSettings.ValidateInput));
        hub.Instances().Register(new PNBlastDefinition(WebThread,typeof(PNStarweaverWebThread),new JObject(),(token,registry)=>PNBuffContentBatch.Fields(PNBuffContentBatch.Object(token)),input=>ValidateThread(input)));
        var webAction=new PNSkillActionDefinition(WebAction,typeof(PNStarweaverWebAction),(a,h)=>ValidateWeb(a,h),PNSkillContextRequirements.Direction,
            (data,references)=>references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"),"movementLock"));
#if UNITY_5_3_OR_NEWER
        webAction.WithView(PNStarweaverWebView.Create);
#endif
        hub.Actions().Register(webAction);
        foreach(bool triangle in new[]{false,true})
        {
            var cooldown=triangle?8:3;var id=triangle?Triangle:Weave;
            var perform=JObject.Parse(@"{'windup':0.5,'recovery':0.35,'operationId':'project_n:create_projectile','data':{'projectileId':'project_n:starweaver_bolt','input':{},'count':3,'spread':18,'damage':{'value':{'amount':150,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}}}");
            if(triangle){perform["windup"]=2.0;perform["recovery"]=1.2;perform["operationId"]=PNBlastGameplayContent.CreateBlast.ToString();perform["data"]=JObject.Parse(@"{'blastId':'project_n:starweaver_triangle_blast','dependency':'Action','input':{'delay':2.0,'tail':1.2,'radius':1.2,'height':0.6,'sides':3,'rotation':0,'value':{'amount':250,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}}");}
            perform["tags"]=new JArray("base:magic");
            var ability=JObject.Parse(@"{'kind':'Cooldown','showInUI':false,'iconPath':'','displayOrder':0,'maximum':1,'initialAmount':1,'recovery':'PerStack','autoRecover':true,'clock':'Entity'}");ability["id"]=id+"_ready";ability["cooldown"]=cooldown;
            hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(id,new JObject{["categoryIds"]=new JArray(triangle?"base:skill":"base:attack"),["affectedByAttackSpeed"]=!triangle,["skill"]=new JObject{["abilities"]=new JArray(ability)},["action"]=new JObject{["id"]=Action.ToString(),["start"]=new JObject(),["perform"]=perform,["exit"]=new JObject(),["cancel"]=new JObject()}}));
        }
        var skills=hub.GetOrCreate<EveSkillDefinition>();
        var fast=(JObject)((JObject)skills.Get(Weave).Data).DeepClone();fast["requires"]=new JArray(PNSkillMetadata.RequiresSidus);fast["skill"]=new JObject();fast["action"]["perform"]["data"]["projectileId"]=FastBolt.ToString();
        skills.Register(new EveSkillDefinition(WeaveSidus,fast));
        var web=(JObject)((JObject)skills.Get(Triangle).Data).DeepClone();web["requires"]=new JArray(PNSkillMetadata.RequiresSidus);
        web["skill"]["abilities"][0]["id"]=Web+"_ready";web["skill"]["abilities"][0]["cooldown"]=10;web["action"]["id"]=WebAction.ToString();
        web["action"]["perform"]=JObject.Parse(@"{
          'range':6,'windup':0.3,'interval':0.3,'minCount':6,'maxCount':8,'near':3,'far':6,'leash':10,'missMin':0.4,'missMax':0.9,'height':0.2,'glow':1.0,'recovery':0.4,'tags':['base:magic'],
          'shot':{'projectileId':'project_n:starweaver_web_needle','input':{},'count':1,'spread':0,'damage':{'value':{'amount':60,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}},
          'thread':{'tail':0.6,'radius':0.08,'height':0.6,'value':{'amount':120,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}}");
        skills.Register(new EveSkillDefinition(Web,web));
    }
    public const int MaxNeedles=16;
    public static void ValidateWeb(PNSkillActionData data,EveRegistryHub hub)
    {
        var p=PNBuffContentBatch.Object(data.Perform);PNBuffContentBatch.Fields(p,"range","windup","interval","minCount","maxCount","near","far","leash","missMin","missMax","height","glow","recovery","tags","shot","thread");
        double Number(string key,double min,double max){double n=PNBuffContentBatch.Number(p,key);if(!(n>=min&&n<=max))throw new FormatException("Invalid Starweaver number: "+key);return n;}
        foreach(var key in new[]{"windup","interval","glow","recovery"})Number(key,.01,10);foreach(var key in new[]{"range","leash"})Number(key,.1,50);Number("height",0,5);
        if(Number("near",.1,50)>Number("far",.1,50)||Number("missMin",0,20)>Number("missMax",0,20))throw new FormatException("A smallest value of the web is above its largest.");
        int least=PNBuffContentBatch.Integer(p,"minCount"),most=PNBuffContentBatch.Integer(p,"maxCount");if(least<1||most<least||most>MaxNeedles)throw new FormatException("The web has 1.."+MaxNeedles+" needles, minCount up to maxCount.");
        PNCreateProjectileOperation.Validate(p["shot"],hub);if(PNBuffContentBatch.Integer(PNBuffContentBatch.Object(p["shot"]),"count")!=1)throw new FormatException("The needles of the web leave one by one.");
        // The threads snap when the last needle has flown, so its flight must be known beforehand.
        var needle=hub.Instances().GetEffectiveKind<PNProjectileDefinition>(EveId.Parse(p["shot"]["projectileId"].Value<string>())).Payload as JObject;
        if(needle?["life"]?["mode"]?.Value<string>()!="Distance"||needle["acceleration"].Value<double>()!=0)throw new FormatException("A needle of the web flies a registered distance at one speed.");
        ValidateThread(ThreadInput((JObject)p["thread"],1+p["glow"].Value<double>(),1,0,1,p["glow"].Value<double>(),p["height"].Value<double>()),hub);
        new PNStatSet(hub).ResolveDamageType(data.PerformTags);
    }
    // One thread of the web: a strip blast on the floor under the needle's path. `flight` is how long the needle takes along it, `glow` the last seconds before the snap, in which it brightens; `lift` how high above the floor it hangs.
    public static void ValidateThread(JToken token,EveRegistryHub hub=null)
    {
        var o=PNBlastSchema.ValidateStrip(token,hub,"flight","glow","lift");double flight=PNBuffContentBatch.Number(o,"flight"),glow=PNBuffContentBatch.Number(o,"glow"),lift=PNBuffContentBatch.Number(o,"lift");
        if(!(flight>0)||!(glow>0)||flight+glow>PNBuffContentBatch.Number(o,"delay")+1e-3)throw new FormatException("A thread is laid by its needle, then it glows, then it snaps: flight + glow must fit in delay.");
        if(!(lift>=0&&lift<=5))throw new FormatException("lift must be in [0, 5].");
    }
    public static JObject ThreadInput(JObject registered,double delay,double length,double rotation,double flight,double glow,double lift)
    {
        var input=(JObject)(registered??throw new FormatException("thread required.")).DeepClone();
        input["delay"]=Math.Round(delay,4);input["length"]=Math.Round(length,3);input["rotation"]=Math.Round(rotation,3);input["flight"]=Math.Round(flight,4);input["glow"]=glow;input["lift"]=lift;return input;
    }
    public static void ValidatePayload(JToken token,EveRegistryHub hub)
    {
        var p=PNBuffContentBatch.Object(token);PNBuffContentBatch.Fields(p,"windup","recovery","operationId","data","tags");
        foreach(var key in new[]{"windup","recovery"}){double n=PNBuffContentBatch.Number(p,key);if(n<=0||n>30)throw new FormatException("Invalid Starweaver timing");}
        var id=EveId.Parse(PNBuffContentBatch.String(p,"operationId"));hub.Operations().GetEffective(id).ValidatePayload(p["data"],hub);
        if(id==PNBlastGameplayContent.CreateBlast)
        {
            var blast=PNBuffContentBatch.Object(p["data"]);var input=PNBuffContentBatch.Object(blast["input"]);
            if(blast["blastId"]?.Value<string>()!=TriangleBlast.ToString()||blast["dependency"]?.Value<string>()!="Action")throw new FormatException("The constellation creates its triangle blast, dependent on the cast.");
            if(Math.Abs(input["delay"].Value<double>()-p["windup"].Value<double>())>1e-6)throw new FormatException("The triangle blast's delay must equal the cast's windup.");
        }
    }
    // The triangle blast is a 3-sided Polygon Blast whose delay is the cast's windup (one authoritative number, checked in ValidatePayload).
    public static void ValidateTriangleInput(JToken token)
    {
        PNBlastSchema.ValidatePolygon(token);
        if(PNBuffContentBatch.Integer(PNBuffContentBatch.Object(token),"sides")!=3)throw new FormatException("The constellation is a triangle: sides must be 3.");
    }
}
