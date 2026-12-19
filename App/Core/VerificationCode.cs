namespace PokeDesk.Core;

// 只解析当前收到的一条通知，不查询历史或将内容交给网络服务。
internal static partial class VerificationCode
{
    private const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.IgnorePatternWhitespace;
    private const string Cue= """
        (?:
          (?:验证|驗證|校验|校驗|动态|動態|确认|確認|安全|登录|登入|認證|认证|一次性)(?:码|碼|密码|密碼|口令|代码|代碼)
          |(?:認証|確認|検証|セキュリティ|ログイン|ワンタイム)(?:コード|パスワード)|(?:인증|보안|확인|로그인)\s*(?:번호|코드)
          |(?:رمز|كود)\s*(?:التحقق|التأكيد|الدخول|الأمان|المرور)|کد\s*(?:تأیید|تایید|ورود)
          |(?:सत्यापन\s*कोड|ओटीपी|รหัสยืนยัน|รหัสผ่านใช้ครั้งเดียว)
          |(?<![a-z])(?:
             (?:verification|security|authentication|confirmation|login|sign[\s-]?in|pass|access|recovery|one[\s-]?time(?:[\s-]+sign[\s-]?in)?|2fa|two[\s-]?factor)[\s-]*(?:code|passcode|password|pin)
             |(?:otp|totp|2fa|mfa)(?:\s+code)?|(?:your|the)\s+code
             |(?:bestätigungs|bestaetigungs|sicherheits|anmelde|verifizierungs|prüf|einmal|zugangs)[\s-]*(?:code|passwort)
             |(?:code|c[oó]digo|codice)\s+(?:de\s+|di\s+|d['’])?(?:v[ée]rification|confirmation|s[ée]curit[ée]|authentification|verificaci[oó]n|verifica(?:ção|cao)?|confirma(?:ção|cao|ci[oó]n)|seguridad|segurança|sicurezza|accesso|acceso)
             |(?:verificatie|bevestigings|inlog)code|(?:doğrulama|güvenlik)\s+kodu|kod\s+(?:weryfikacyjny|potwierdzenia)
             |код\s+(?:подтверждения|входа|проверки|безопасности|для\s+входа)|mã\s+(?:xác\s+(?:nhận|thực)|otp)|kode\s+(?:verifikasi|keamanan)
          )(?![a-z])
        )
        """;

    // 只有身份验证动作明确时，普通“代码”和“输入”才可能指向验证码。
    [GeneratedRegex(Cue,Options)]
    private static partial Regex Keywords();
    [GeneratedRegex("""
        (?:完成|进行|進行|用于|用於|本次|以便|确认|確認|安全|身份|身分|帳戶|账户|登录|登入|二次|双重|雙重)
        (?:驗證|验证|认证|認證|登录|登入|核验|核驗|重置密码|重設密碼)
        |(?:验证|驗證)您?的?(?:身份|身分|账户|帳戶|手机|手機)
        |(?<![a-z])(?:to\s+(?:log\s*in|sign\s*in|verify|authenticate|confirm\s+your\s+identity)
        |verify\s+(?:your\s+)?(?:login|identity|phone|account|email))(?![a-z])
        """,Options)]
    private static partial Regex Intent();

    // 完整词元优先，避免从标识符中间截取。只合并常见数字分组，不合并两段任意的候选码。
    [GeneratedRegex("""
        (?<![A-Za-z0-9_@+./-])
        (?:[Gg]-[0-9]{6}|[0-9]{3}[ -][0-9]{3}|[0-9]{4}[ -][0-9]{4}|
           [0-9]{2}(?:[ -][0-9]{2}){2}|[0-9](?:[ ][0-9]){5}|[A-Za-z0-9]{4,10})
        (?![A-Za-z0-9_@/]|[.-][A-Za-z0-9]|,[0-9]{3}(?![0-9]))
        """,RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Tokens();
    [GeneratedRegex(@"(?:https?://|www\.)\S+|[a-z0-9._%+-]{1,64}@[a-z0-9.-]+\.[a-z]{2,}",Options)]
    private static partial Regex Links();
    private const string Domain=@"(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}";
    [GeneratedRegex(@"\A@"+Domain+@"[ ]\#(?<code>[a-z0-9]{4,10})(?:[ ]%"+Domain+@")?\z",Options)]
    private static partial Regex BoundLine();

    // 只排除贴着具体候选的其他字段，不能因为整条消息包含金额就忽略真正的验证码。
    private const string Currency="usd|eur|cny|rmb|inr|gbp|jpy|krw|hkd|aud|cad|sgd|twd|chf|brl";
    [GeneratedRegex($$"""
        (?:订单|訂單|单号|單號|流水|编号|編號|尾号|尾號|卡号|卡號|热线|客服|电话|電話|错误|錯誤|金额|金額|取件|快递|积分|优惠|優惠|折扣|航班|座位|
        \b(?:order|invoice|tracking|ticket|ref(?:erence)?|transaction|ending|last|card|phone|contact|call|support|hotline|error|flight|coupon|promo|discount|amount|total|{{Currency}})\b)
        (?:\s*(?:号|號|码|碼|编号|尾号|为|是|后四位|number|no\.?|id|in|is|code)){0,3}[\s:#*=.-]{0,10}\z
        |(?:[\p{Sc}+]|\*{2,}|(?:sent|texted|emailed)\s+to)\s*\z
        |(?<![0-9])(?:\+[0-9]{1,3}\s+)?[0-9]{1,3}[ -]\z
        """,Options|RegexOptions.RightToLeft)]
    private static partial Regex OtherField();
    [GeneratedRegex($$"""
        \A\s*(?:[年月日时分秒元块折%‰]|美元|人民币|分钟|小时|个积分|已(?:失效|过期|作废|過期)|
        (?:minutes?|mins?|seconds?|secs?|hours?|days?|points?|{{Currency}}|expired)\b|
        (?:is|has)\s+(?:expired|invalid)\b)
        """,Options)]
    private static partial Regex OtherUnit();
    [GeneratedRegex(@"(?:%\s*off\b|\b(?:discount|promo|coupon|sale|checkout|redeem|voucher|deal)\b|优惠|折扣|立减|领取红包)",Options)]
    private static partial Regex Marketing();
    [GeneratedRegex(@"(?:[a-z]+://|已失效|已过期|发送失败|已发送至|错误|失敗|失败|\b(?:expired|invalid|failed|blocked|error|support|hotline|sent\s+to|available|minutes?|contact)\b)",Options)]
    private static partial Regex InvalidGap();
    [GeneratedRegex("""
        \A(?:is|ist|lautet|est|es|è|é|là|(?:anda\s+)?adalah|это|هو|为|為|是|は|が|은|는|입니다|is\s+(?:your|the)|as\s+your|
        ist\s+ihr|es\s+tu|est\s+votre|é\s+seu|是您?的?|为您?的?|คือ|请(?:使用|输入|填写)|请勿泄露)\z
        """,Options)]
    private static partial Regex Connector();
    [GeneratedRegex(@"(?:使用|输入|輸入|填写|填寫|(?:代[码碼])|登录|登入|验证|驗證|\b(?:use|enter|type|input|code|is|lautet|est|es|è)\b)[\s:=#]*\z",Options|RegexOptions.RightToLeft)]
    private static partial Regex Prefix();
    [GeneratedRegex(@"^\s*(?:以?完成|进行|進行|用[于於]|以?验证|以?驗證|to\b|is\b)",Options)]
    private static partial Regex Suffix();
    [GeneratedRegex(@"\A\s*[,/]?\s*\z",Options)]
    private static partial Regex Alternative();
    [GeneratedRegex(@"\A\s*(?:\bor\b|\boder\b|\bou\b|或者|或)\s*\z",Options)]
    private static partial Regex ExplicitChoice();
    [GeneratedRegex(@"[\u200B\u200C\u200D\u2060\uFEFF\u200E\u200F\u061C]")]
    private static partial Regex Invisible();
    private static readonly HashSet<string> Words=new(StringComparer.OrdinalIgnoreCase)
    {
        "code","your","this","that","please","enter","verify","valid","expires","expire",
        "minutes","minute","seconds","will","sent","from","with","only","must","never",
        "share","request","login","sign","password","account","security","verification","confirm","about",
        "using","here","nicht","bitte","gültig","lautet","pour","votre","http","https",
        "required","failed","invalid","expired","incorrect","locked","used","reset","requested","warning",
        "support","time","null","herein","ready","limited","copied","send","needed","active",
        "soon","again","generating","generated","received","pending","changed","success","successful","attempts",
        "blocked","disabled","enabled","resetting","validity","missing","correct","wrong","available","revoked",
        "rejected","protected","message","notice","requesting","provide","customer","currently","being","order",
        "help","following","email","phone","service","issued","device","access","action","number",
        "authentication","signin","text","welcome","delivery","already","next","below","anmelden",
    };
    // 保留系统已能直接处理的英文原文。其他语言由通知附注提供统一提示，不改会话正文。
    [GeneratedRegex(@"\bverification\s+code\s*(?:is\s*)?[:：=]?\s*(?:G-)?(?<code>[a-z0-9]{4,10})(?![a-z0-9])",Options)]
    private static partial Regex NativePrompt();
    internal static bool HasPrompt(string preview,string code)=>
        NativePrompt().Match(preview) is {Success:true} match&&match.Groups["code"].Value==code;

    private readonly record struct Hint(int Start,int End,int Strength);
    private readonly record struct Pick(string Code,int Score,int End);
    // 仅在相邻分句内对比，分数是证据权重，不是概率。
    private const int Radius=52,Minimum=65,Margin=13;
    private const int Strong=44,Generic=32,Context=34;
    private const string Punctuation=" \r\n\t:=-–—,.'\"‘’“”「」『』【】[]()#*⋅·";
    internal static string? Find(string text)
    {
        if(text.Length is <4 or >4096)return null;
        string clean=Normalize(text);
        // 域名绑定格式只在最后一整行成立。普通正文中的邮箱、标签不能充当绑定行。
        string? bound=null;
        int last=clean.LastIndexOf('\n')+1;
        if(last<clean.Length&&clean[last]=='@'&&BoundLine().Match(clean[last..]) is {Success:true} binding)
        {
            bound=binding.Groups["code"].Value;
            clean=clean[..last].TrimEnd();
        }
        if(clean.Contains('@')||clean.Contains("://")||clean.Contains("www.",StringComparison.OrdinalIgnoreCase))
            clean=Links().Replace(clean," ");
        var hints=new List<Hint>();
        bool? promotional=null;
        foreach(var hit in Keywords().EnumerateMatches(clean))
        {
            var label=clean.AsSpan(hit.Index,hit.Length);
            bool generic=label.StartsWith("your ",StringComparison.OrdinalIgnoreCase)||label.StartsWith("the ",StringComparison.OrdinalIgnoreCase);
            if(generic&&(promotional??=Marketing().IsMatch(clean)))continue;
            hints.Add(new(hit.Index,hit.Index+hit.Length,generic?Generic:Strong));
        }
        foreach(var hit in Intent().EnumerateMatches(clean))hints.Add(new(hit.Index,hit.Index+hit.Length,Context));
        if(hints.Count==0)return bound;
        hints.Sort((a,b)=>a.Start.CompareTo(b.Start));
        int first=0;
        Pick best=default,second=default,previous=default;
        foreach(var token in Tokens().EnumerateMatches(clean))
        {
            int start=token.Index,end=start+token.Length;
            while(first<hints.Count&&hints[first].End<start-Radius)first++;
            if(first==hints.Count)break;
            if(hints[first].Start>end+Radius)continue;
            var raw=clean.AsSpan(start,token.Length);
            var before=clean.AsSpan(Math.Max(0,start-Radius),Math.Min(start,Radius));
            var after=clean.AsSpan(end,Math.Min(clean.Length-end,Radius));
            var value=raw.StartsWith("G-",StringComparison.OrdinalIgnoreCase)?raw[2..].ToString():raw.ToString().Replace("-","").Replace(" ","");
            bool letters=value.AsSpan().IndexOfAnyInRange('0','9')<0;
            bool digits=value.AsSpan().IndexOfAnyExceptInRange('0','9')<0;
            if(digits&&value.Length>8||letters&&Words.Contains(value))continue;
            if(OtherUnit().IsMatch(after)||OtherField().IsMatch(before))continue;
            if(previous.Score>=Minimum&&previous.Code!=value&&start-previous.End<=12)
            {
                var between=clean.AsSpan(previous.End,start-previous.End);
                if(ExplicitChoice().IsMatch(between)||(!letters||value.Any(char.IsAsciiLetterUpper))&&Alternative().IsMatch(between))return null;
            }
            int score=0;
            for(int i=first;i<hints.Count&&hints[i].Start<=end+Radius;i++)
            {
                var h=hints[i];
                bool forward=h.End<=start;
                if(!forward&&h.Start<end)continue;
                int distance=forward?start-h.End:h.Start-end;
                if(distance>Radius)continue;
                var gap=clean.AsSpan(forward?h.End:end,distance);
                score=Math.Max(score,Score(h.Strength,gap,forward,value,letters,digits,before,after));
            }
            if(score==0)continue;
            var pick=new Pick(value,score,end);
            previous=pick;
            if(score<Minimum-Margin)continue;
            if(best.Code==value){if(score>best.Score)best=pick;continue;}
            if(score>best.Score){second=best;best=pick;}
            else if(score>second.Score)second=pick;
        }
        if(bound!=null)
        {
            if(best.Score>=Minimum&&best.Code!=bound||second.Score>=Minimum&&second.Code!=bound)return null;
            return bound;
        }
        return best.Score>=Minimum&&best.Score-second.Score>=Margin?best.Code:null;
    }
    private static int Score(int strength,ReadOnlySpan<char> gap,bool forward,string value,bool letters,bool digits,
        ReadOnlySpan<char> before,ReadOnlySpan<char> after)
    {
        if(gap.ContainsAny("。！？!?;；")||gap.Contains(". ",StringComparison.Ordinal)||InvalidGap().IsMatch(gap))return 0;
        var middle=gap.Trim(Punctuation);
        bool linked=middle.Length!=0&&Connector().IsMatch(middle);
        bool direct=middle.IsEmpty||linked;
        bool marked=before.TrimEnd().EndsWith(":")||before.Length>0&&"【[『「(‘“\"#=".Contains(before[^1]);
        bool command=Prefix().IsMatch(before)||Suffix().IsMatch(after);
        if(strength==Context&&!command&&!marked)return 0;
        if(letters)
        {
            // 纯字母需要上下文支撑。避免把品牌、普通叙述或后续句子当作验证码。
            if(!forward&&!linked&&!command)return 0;
            if(!linked&&!marked&&!command&&(!direct||!value.All(char.IsAsciiLetterUpper)))return 0;
            if(char.IsAsciiLetterUpper(value[0])&&value.AsSpan(1).IndexOfAnyInRange('A','Z')<0&&!marked)return 0;
            if(value.All(char.IsAsciiLetterLower)&&!linked&&!marked)return 0;
        }
        // 语义、距离、形态和分隔方式分别计分。同一候选重复出现只采用最高分。
        int score=strength+Math.Max(4,23-gap.Length/2);
        score+=digits?value.Length==6?12:8:letters?4:11;
        if(direct)score+=14;
        if(marked||command)score+=9;
        if(gap.ContainsAny(",，、"))score-=command?5:10;
        if(gap.Contains('\n')&&!direct)score-=4;
        return score;
    }
    private static bool Utf16Valid(string text)
    {
        for(int i=0;i<text.Length;i++)
            if(char.IsSurrogate(text[i]))
            {
                if(!char.IsSurrogatePair(text,i))return false;
                i++;
            }
        return true;
    }
    private static string Normalize(string text)
    {
        if(Ascii.IsValid(text))return text.Trim();
        // 无效的 UTF-16 片段不能交给 Normalize，也不能拼接成一个新码值。
        if(!Utf16Valid(text))return "";
        string clean=text.Normalize(NormalizationForm.FormKC);
        clean=Invisible().Replace(clean,"").Trim();
        if(clean.Any(c=>c is '‐' or '‑' or '−'||c>'9'&&char.IsDigit(c)))
            clean=string.Create(clean.Length,clean,(dst,src)=>{
                for(int i=0;i<src.Length;i++)dst[i]=src[i] switch{
                    '‐' or '‑' or '−'=>'-',var c when char.IsDigit(c)=>(char)('0'+(int)char.GetNumericValue(c)),var c=>c};
            });
        return clean;
    }
}
