# ONI 내부 구조 — 실측 기록

계획서 부록 A의 "미확인" 항목을 디컴파일로 확정한 기록이다.
추측이 아니라 `Assembly-CSharp.dll`을 `ilspycmd`로 디컴파일한 실제 코드에 근거한다.

- 대상: 게임 빌드 **744825**, Unity 6000.3.5f2
- 도구: `ilspycmd` 10.1.1.8388 (`dotnet tool install -g ilspycmd`)
- 확인 일시: 2026-08-01

```powershell
$env:DOTNET_ROLL_FORWARD="Major"
& "$env:USERPROFILE\.dotnet\tools\ilspycmd.exe" -t Immigration `
  "D:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded\OxygenNotIncluded_Data\Managed\Assembly-CSharp.dll"
```

---

## 1. Telepad (프린팅 팟)

```csharp
public class Telepad : StateMachineComponent<Telepad.StatesInstance>
{
    protected override void OnSpawn()   { ...; Components.Telepads.Add(this); }
    protected override void OnCleanUp() { Components.Telepads.Remove(this); }

    public void OnAcceptDelivery(ITelepadDeliverable delivery) { ... }
    public void AddNewBaseMinion(GameObject minion, bool extra_power_banks) { ... }
    public float GetTimeRemaining() { ... }
    public bool IsColonyLost() { ... }
}
```

### ★ 중요: ONI는 이미 팟 여러 개를 전제하고 있다

`Components.Telepads`는 **컬렉션**이고 `Telepad`이 스스로 등록/해제한다.
게임 코드 여러 곳이 이 목록을 순회한다. 팟을 하나 더 심는다고 해서 자료구조가 깨지지 않는다.

**계획서가 Phase 3의 최대 위험으로 본 "팟 단일 전제"는 실제보다 약하다.**
남은 문제는 팟의 *존재*가 아니라 팟에 딸린 *전역 상태*(아래 2번)다.

### 소유권 부착 지점

- `OnSpawn` → `OwnershipComponent` 부착 및 등록 (Phase 3)
- `OnAcceptDelivery` → 출력된 복제체에 팟 소유자 상속 (Phase 4)

### worldId 획득 방법 확인됨

```csharp
base.gameObject.GetComponent<KSelectable>().GetMyWorldId()
```

`OwnershipRecord.WorldId`를 런타임에 채울 수 있다. 계획서 §2.7(G6)의 전제가 성립한다.

---

## 2. Immigration (인쇄 주기) — G4의 실제 난이도

```csharp
public class Immigration : KMonoBehaviour, ISaveLoadable, ISim200ms, IPersonalPriorityManager
{
    public static Immigration Instance;         // 싱글톤

    [Serialize] public  float timeBeforeSpawn;  // 전역 타이머 1개
    [Serialize] private bool  bImmigrantAvailable;
    [Serialize] private int   spawnIdx;         // 누적 출력 횟수

    public float[] spawnInterval;               // spawnIdx로 인덱싱
    public int[]   spawnTable;

    public void Sim200ms(float dt)
    {
        if (!IsHalted() && !bImmigrantAvailable)
        {
            timeBeforeSpawn -= dt;
            if (timeBeforeSpawn <= 0f) bImmigrantAvailable = true;
        }
    }

    private bool IsHalted()
    {
        foreach (Telepad item in Components.Telepads.Items)
            if (item.GetComponent<Operational>()?.IsOperational == true) return false;
        return true;   // 팟이 하나도 가동 중이 아니면 정지
    }

    public int EndImmigration()
    {
        bImmigrantAvailable = false;
        spawnIdx++;
        timeBeforeSpawn = spawnInterval[Math.Min(spawnIdx, spawnInterval.Length - 1)];
        return spawnTable[Math.Min(spawnIdx, spawnInterval.Length - 1)];
    }
}
```

### 확정된 사실

| | |
|---|---|
| 싱글톤인가 | **그렇다** — `public static Immigration Instance` |
| 타이머 개수 | **1개** — `timeBeforeSpawn` 전역 |
| 팟별 상태 | **없음** — 팟은 `IsHalted()`의 게이트로만 쓰인다 |

### G4(팟별 독립 타이머)가 실제로 요구하는 것

단순히 타이머를 복제하는 문제가 아니다. **`spawnIdx`가 난이도 곡선을 결정한다.**

`spawnInterval[spawnIdx]`, `spawnTable[spawnIdx]` — 출력할수록 간격이 늘어난다.

- **공유 `spawnIdx`**: 2인이면 간격이 2배 속도로 증가 → 각자 체감 인쇄 속도가 절반
- **팟별 `spawnIdx`**: 각자 싱글플레이와 동일한 곡선 → 전체 인구는 2배

계획서 G4에서 "2인이면 인쇄 속도 2배 = 밸런스 문제"라고 적은 바로 그 지점이며,
**팟별 독립을 택했으므로 `spawnIdx`도 팟별로 분리해야 한다.**

### 구현 방향

`Immigration`의 `[Serialize]` 3개(`timeBeforeSpawn`, `bImmigrantAvailable`, `spawnIdx`)를
팟에 붙는 컴포넌트로 옮긴다. `Immigration.Instance`는 남겨두되(다른 코드가 참조한다)
타이머 진행과 `EndImmigration`을 팟 단위로 우회시킨다.

`Immigration`이 이미 `KMonoBehaviour` + `[Serialize]` 구조이므로,
`OwnershipComponent`와 동일한 패턴(컴포넌트에 상태를 얹고 세이브에 태우기)이 그대로 적용된다.

> 주의: `Sim200ms`는 `ISim200ms` 인터페이스 구현이다. Harmony로 가로챌 때
> 인터페이스 디스패치가 아니라 실제 메서드를 대상으로 잡아야 한다.

---

## 3. 템플릿 스탬프 — Phase 3b의 기반

계획서 §2.6(G5)에서 "월드젠 개조가 아니라 생성 후 템플릿 스탬프"를 택했는데,
그 방식이 **추측이 아니라 실제 public API로 존재함**을 확인했다.

### TemplateLoader.Stamp — 런타임 배치 진입점

```csharp
public static class TemplateLoader
{
    // ★ public static. 런타임에 임의 위치로 템플릿을 찍을 수 있다.
    public static void Stamp(TemplateContainer template, Vector2 rootLocation, System.Action on_complete_callback)
    {
        ActiveStamp item = new ActiveStamp(template, rootLocation, on_complete_callback);
        activeStamps.Add(item);
    }

    public static GameObject PlaceBuilding(Prefab prefab, int root_cell);
    public static GameObject PlacePickupables(Prefab prefab, int root_cell);
    public static GameObject PlaceOtherEntities(Prefab prefab, int root_cell);
    public static GameObject PlaceElementalOres(Prefab prefab, int root_cell);
    public static void PlaceUtilityConnection(GameObject spawned, Prefab bc, int root_cell);
    public static void ApplyGridProperties(int baseX, int baseY, TemplateContainer template);
}
```

**비동기 다단계 처리**다. `BuildPhase1`~`BuildPhase4`로 나뉘어 진행되고
(셀 → 건물 → 픽업 가능 항목 → 기타 엔티티/광석), 완료 시 콜백이 호출된다.
즉 스탬프 직후에 팟이 존재한다고 가정하면 안 되고, **`on_complete_callback` 안에서** 찾아야 한다.

### TemplateCache — 템플릿 로딩

```csharp
public static class TemplateCache
{
    private const string defaultAssetFolder = "bases";

    public static void Init();
    public static TemplateContainer GetTemplate(string templatePath);   // YAML 로드 + 캐시
    public static bool TemplateExists(string templatePath);
    public static string RewriteTemplateYaml(string scopePath);
}
```

`TemplateContainer`는 `cells`, `buildings`, `pickupables`, `elementalOres`,
`backwallEntities`, `otherEntities`와 `GetTemplateBounds(position, padding)`를 가진다.
**경계 계산이 내장돼 있으므로 배치 위치 겹침 검사에 그대로 쓸 수 있다.**

### 3b 구현 경로 (확정)

```
1. 월드가 쓴 시작 베이스 템플릿 경로를 얻는다
2. TemplateCache.GetTemplate(경로)        → TemplateContainer
3. GetTemplateBounds 로 후보 위치의 겹침·여유 검사
4. TemplateLoader.Stamp(template, 위치, onComplete)
5. onComplete 안에서 새 Telepad 을 찾아 2번째 플레이어에게 배정
   (TelepadOwnershipPatch.ResolveOwnerFor 를 이 정보로 확장)
```

---

## 4. 바닐라의 시작 베이스 배치 경로

`ProcGen.World` (**`Assembly-CSharp-firstpass.dll`**, 네임스페이스 `ProcGen`):

```csharp
public class World : IHasDlcRestrictions
{
    public string startingBaseTemplate { get; set; }              // 예: "bases/sandstoneBase"
    public MinMax startingBasePositionHorizontal { get; private set; }  // 기본 (0.5, 0.5)
    public MinMax startingBasePositionVertical   { get; private set; }  // 기본 (0.5, 0.5)
}
```

`ProcGenGame.TemplateSpawning` (**`Assembly-CSharp.dll`**):

```csharp
private static void SpawnStartingTemplate(WorldGenSettings settings, List<TerrainCell> terrainCells, ...)
{
    // 시작 위치는 월드 그래프에서 태그로 지정된 노드다
    TerrainCell terrainCell = terrainCells.Find(tc => tc.node.tags.Contains(WorldGenTags.StartLocation));

    if (settings.world.startingBaseTemplate.IsNullOrWhiteSpace()) return;

    TemplateContainer template = TemplateCache.GetTemplate(settings.world.startingBaseTemplate);
    Vector2I position = new Vector2I((int)terrainCell.poly.Centroid().x, (int)terrainCell.poly.Centroid().y);
    RectInt templateBounds = template.GetTemplateBounds(position, s_poiPadding);

    if (IsPOIOverlappingBounds(placedPOIBounds, templateBounds)) { ... }
}
```

### 확정된 사실

| | |
|---|---|
| 템플릿 경로 출처 | `settings.world.startingBaseTemplate` — **하드코딩 불필요** |
| 위치 선정 | `WorldGenTags.StartLocation` 태그가 붙은 `TerrainCell`의 중심 |
| 겹침 검사 | `GetTemplateBounds(position, padding)` + `IsPOIOverlappingBounds` 가 이미 존재 |
| 위 경로의 실행 시점 | **월드 생성 중** (`WorldGenSettings`, `terrainCells` 가 살아있을 때) |

---

## 5. 3b 설계 결론

### 바닐라 경로는 재사용할 수 없다

`SpawnStartingTemplate`은 월드 생성 중에만 동작한다. `terrainCells`와 `WorldGenSettings`는
게임이 로드된 뒤에는 존재하지 않는다.

**그리고 이 모드의 호스팅은 언제나 이미 생성된 월드에서 시작한다** (§6 참조).
따라서 월드젠 후킹은 선택지가 아니며, 런타임 스탬프가 **유일하게 가능한 방법**이다.
계획서 §2.6(G5)이 택한 방향이 결과적으로 유일한 정답이었다.

### 구현 경로

```
1. 현재 월드의 startingBaseTemplate 경로를 얻는다
   (ProcGen.World — 로드된 월드에서 접근 경로 확인 필요)
2. TemplateCache.GetTemplate(경로)                → TemplateContainer
3. 2번째 시작 위치를 직접 고른다  ← 바닐라 로직 재사용 불가, 우리가 짜야 함
4. TemplateContainer.GetTemplateBounds(pos, pad)  → 겹침·여유 검사
5. TemplateLoader.Stamp(template, pos, onComplete)
6. onComplete 안에서 새 Telepad 을 찾아 배정
   (TelepadOwnershipPatch.ResolveOwnerFor 확장)
```

**3번이 3b의 실제 난제다.** 바닐라는 월드 그래프의 `StartLocation` 태그에 의존하는데,
로드된 월드에는 그 그래프가 없다. 직접 판정해야 한다.

- 기존 팟에서 최소 거리 이상
- 템플릿 footprint 만큼의 여유 공간
- 진공/우주 구간 회피
- 기존 건조물과 비겹침

### 남은 미확인 항목

- 로드된 월드에서 `ProcGen.World` (따라서 `startingBaseTemplate`) 에 접근하는 경로.
  `SettingsCache.worlds` 또는 `ClusterManager` → `WorldContainer` 경유로 추정되나 미확인.
- 시작 구역 자원이 템플릿에 포함되는지. `TemplateContainer`에 `pickupables`,
  `elementalOres` 필드가 있으므로 포함될 가능성이 높으나 실제 YAML 미확인.

---

## 6. 호스팅은 언제나 기존 세이브에서 시작한다

`ONI_Together/Menus/HostLobbyConfigScreen.cs`:

```csharp
MultiplayerSession.ShouldHostAfterLoad = true;
if (mainMenu.saveFileEntries.Count > 0)
    mainMenu.LoadGame();     // 세이브가 있으면 불러오기
else
    mainMenu.NewGame();      // 세이브가 0개일 때만 새 게임
```

upstream의 의도된 동작이다. 새 월드로 플레이하려면
**싱글플레이에서 생성·저장 → 그 세이브를 호스팅**하는 순서를 거쳐야 한다.

§5의 "월드젠 후킹 불가" 결론이 여기서 나온다.

---

## 7. Phase 3a 실증 결과 (2026-08-01)

게임 빌드 744825, 호스트 세션에서 확인.

```
[Ownership] action=register netId=1060217590 owner=76561198084204138 type=PrintingPod world=0 result=ok
```

세이브 파일(`클럽하우스.sav`) offset 16946 평문 영역:

```
ONI_Together.Networking.Ownership.OwnershipComponent
    OwnerId .... OwnedTypeRaw .... WorldId
```

**런타임에 `AddOrGet` 으로 붙인 컴포넌트가 KSerialization 직렬화 템플릿에 정상 등록된다.**
사전에 가장 우려했던 실패 모드는 발생하지 않았다.

- 인스턴스 값은 세이브의 압축 구간에 있어 정적 검사로는 읽을 수 없다
- **로드 후 복원 경로는 아직 미검증.** `[TelepadOwnership] Pod netId=... restored for ...`
  로그가 이미 코드에 있으므로, 해당 세이브를 호스트로 로드하면 자동으로 확인된다

---

## 4. 계획서에 반영할 사항

| 항목 | 변경 |
|---|---|
| Phase 3 위험도 | **하향** — `Components.Telepads`가 이미 복수형이라 팟 추가 자체는 안전 |
| Phase 4 (G4) 난이도 | **상향** — 타이머뿐 아니라 `spawnIdx` 난이도 곡선까지 팟별 분리 필요 |
| 부록 A worldId | **확정** — `GetMyWorldId()`로 획득 가능 |
| 부록 A `Immigration` 싱글톤 | **확정** — `public static Immigration Instance` |

---

## 8. 2인 세션 실증 (2026-08-01)

호스트 PC(`76561198084204138`) + 클라이언트 PC(`76561199073336502`), 게임 빌드 744825.
양쪽 모드 DLL SHA256 동일 확인 (`42104eb7...b10d`).

### 발신자 귀속 (Phase 1)

호스트 로그:
```
[PacketSender] First packet attributed to 76561199073336502 via GameStateRequestPacket.
               local=76561198084204138 host=76561198084204138 isHost=True
```

클라이언트 로그:
```
[PacketSender] First packet attributed to 76561198084204138 via GameStateRequestPacket.
               local=76561199073336502 host=76561198084204138 isHost=False
```

호스트는 클라이언트 패킷을 클라이언트에게, 클라이언트는 수신 패킷을 호스트에게 귀속시킨다.
`Unattributed` 경고 양쪽 0건. **권한 검사를 올릴 토대가 검증됐다.**

### 소유권 동기화 (Phase 3a)

세이브 전송이 실제로 일어났다:
```
[SaveFileRequest] Starting SECURE transfer of '클럽하우스2.sav' (1.54 MB) in 7 chunks
[SaveFileRequest] SECURE transfer complete.
```

클라이언트 로그:
```
[Ownership] action=register netId=1060217590 owner=76561198084204138 type=PrintingPod world=0 result=ok
```

**소유권 패킷을 한 개도 만들지 않았는데 클라이언트가 정확한 소유자와 동일한 netId를 갖는다.**
Phase 2에서 별도 메타데이터 대신 컴포넌트 직렬화를 택한 판단이 입증됐다.
계획서 Phase 3 완료 조건 "호스트와 클라이언트에서 동일한 ID 확인"도 함께 통과.

### 판정 기준의 결함 (기록)

클라이언트에서는 `[TelepadOwnership] ... restored` 가 찍히지 않았다.
컴포넌트 `OnSpawn` 순서 때문에 `Telepad.OnSpawn` 패치가 먼저 돌면서 `HasOwner=false` 로 관측했고,
클라이언트이므로 조용히 반환했다. 등록은 그 뒤 `OwnershipComponent.OnSpawn` 이 수행했다.

동작은 정상이나 **로그가 실제 상태를 반영하지 못한다.** `restored` 라인만 판정 기준으로 삼았다면
정상 동작을 실패로 오판했을 것이다. 로그를 상태와 일치시켜야 한다.

### 별건: upstream 경고

`[PacketSender] No connection found for SteamID 0` 244줄.
우리 코드가 아니라 upstream `PacketSender.SendToPlayer` 의 경고이며 접두사가 우연히 겹친다.
`Connection ... fully established` 가 3회 찍힌 것으로 보아 재접속이 있었고,
그 시점부터 주기적 동기화가 사라진 플레이어에게 계속 전송을 시도하는 것으로 보인다.
예외 0건이고 세션은 정상 동작하여 지금은 손대지 않는다. 진단 로그를 묻히게 하는 소음이므로 추후 처리.

---

## 9. Phase 4 실증 — 소유권 전달 경로 3종 (2026-08-01)

빌드 `2026-08-01 20:59 feature/duplicant-ownership@ab95c18`, 양쪽 PC 동일 확인.

호스트:
```
12:10:04.040 action=assign netId=-37802731 owner=76561198084204138 type=Duplicant actor=76561199073336502
```

클라이언트:
```
12:02:21.769 action=restore netId=1060217590   type=PrintingPod    <- 세이브 전송
12:02:22.846 action=restore netId=-1739327875  type=Duplicant      <- 세이브 전송
12:10:04.127 action=sync    netId=-37802731    type=Duplicant      <- 실시간 패킷
```

87ms 간격, netId·소유자 일치. **소유권 전달 경로 3종이 모두 검증됐다.**

| 경로 | 대상 | 수단 |
|---|---|---|
| `assign` | 호스트가 결정 | 로컬 |
| `restore` | 세션 시작 전부터 있던 것 | 세이브(로드/전송) |
| `sync` | 세션 중 생긴 것 | `OwnershipSyncPacket` |

### 부수 확인: 발신자 컨텍스트가 실사용됐다

호스트 로그의 `actor=76561199073336502` 는 **클라이언트가 인쇄를 지시했음**을 호스트가 기록한 것이다.
Phase 1 의 `PacketContext` 가 진단이 아닌 실제 기록에 쓰인 첫 사례이며, 권한 검사가 읽을 값이 바로 이것이다.

### upstream 버그: ScheduleAssignmentPacket

```
[GameClient] Failed to handle incoming packet: System.NullReferenceException
  at ONI_Together.Networking.Packets.Social.ScheduleAssignmentPacket.Apply()
```

복제체 인쇄 직후 발생. **우리가 소유권 패킷에서 대비한 것과 동일한 경합**이다 —
호스트가 새 복제체에 대한 패킷을 보냈는데 클라이언트에 아직 그 객체가 없다.
upstream 은 이 경우를 처리하지 않는다.

같은 순간 `OwnershipSyncPacket` 은 10ms 뒤 정상 처리됐다(`action=sync`).
`_pending` 대기열 설계가 실제로 필요했음이 확인된 셈이다.

전송 계층 `try/catch` 에 잡혀 크래시는 없으나 **클라이언트에서 새 복제체의 스케줄 배정이 실패**한다.
우리 기능과 무관한 선재 버그이므로 기록만 하고 손대지 않는다.
고칠 경우 처방은 동일하다: 객체가 없으면 버리지 말고 대기시켰다가 스폰 시 적용.

---

## 10. Phase 5 실증 — 권한 제어 (2026-08-01)

빌드 `feature/permission-service@d8c9c90`.

```
[StartingCrew] Claimed 10 previously unowned duplicant(s) for the nearest pod owner.

action=assign  x10  type=Duplicant  owner=76561198084204138
action=denied  command=move  x9     actor=76561199073336502  owner=76561198084204138
```

거부된 복제체 6종 중 **5종이 이번에 배정된 시작 크루**다. 예외 0건.

**계획서 Phase 5 완료 조건 대조**

| 조건 | 결과 |
|---|---|
| 자신의 복제체 명령 성공 | ✅ 호스트 정상 조작 |
| 다른 플레이어 복제체 명령 실패 | ✅ 거부 9건 |
| 호스트에서 권한 검증 | ✅ 패킷 수신 시점에서 거부 |
| 패킷 변조 시에도 호스트가 거부 | ✅ 구조상 성립 (클라 UI 무관) |
| 클라이언트 UI 비활성화 | ❌ 미구현 (Phase 8) |

### 두 번 겪은 같은 실수: 게이트를 잘못된 시점에 둔 것

1차 시도에서 `[StartingCrew]` 가 아예 안 찍혔다. 원인은 로그 옆줄에 있었다.

```
[Build] ... | local=76561198084204138 host=0 inSession=False
```

**`Game.OnSpawn` 시점에는 호스팅이 아직 성립하지 않았다.** 세이브 로드가 끝난 뒤에 설정된다.
거기서 `IsHostInSession` 으로 걸러버려 예약 자체가 안 걸렸다.

게이트는 *예약 시점*이 아니라 *실행 시점*에 있어야 한다. "세션 준비 완료"를 알리는 이벤트가 없어
제한 횟수 재시도로 처리했다.

> 이는 Phase 3a 에서 `TelepadOwnershipPatch` 가 복원을 관측할 수 없는 자리에서 보고하던 것과
> **같은 종류의 실수**다. 상태를 판단하는 코드가 그 상태를 볼 수 있는 시점에 있는지 먼저 확인할 것.

### 정책: 무소유 객체는 개방

레지스트리의 fail-closed 와 다른 개념이다.

- 레지스트리: 기록에 없으면 소유자라고 **주장하지 않는다**
- 권한: 아무도 주장하지 않은 것은 **보호하지 않는다**

시작 크루 배정이 들어오면서 복제체는 더 이상 이 경로에 도달하지 않는다. 백스톱으로만 남는다.

---

## 11. 3b 구현 경로 확정

### 런타임에 시작 베이스 템플릿을 얻는 법 (확인 완료)

```csharp
// WorldContainer.worldType 이 ProcGen 월드 경로다
WorldContainer wc  = ClusterManager.Instance.GetWorld(worldId);
ProcGen.World def  = ProcGen.SettingsCache.worlds.GetWorldData(wc.worldType);
string templatePath = def.startingBaseTemplate;          // 예: "bases/sandstoneBase"

TemplateContainer template = TemplateCache.GetTemplate(templatePath);
TemplateLoader.Stamp(template, position, onComplete);
```

- `ProcGen.SettingsCache.worlds` — `public static Worlds`
- `Worlds.GetWorldData(string)` / `HasWorld(string)` — 확인됨
- `WorldContainer.worldType` — `public string`

**하드코딩 불필요.** 월드 정의에서 읽으므로 바이옴에 맞는 시작 구역이 나온다.

### 건물 단독 배치는 불가능하다

완성 건물을 심는 API 자체는 있다 (모드의 `BuildingSyncer.SpawnBuilding` 이 이미 쓴다):

```csharp
BuildingDef def = Assets.GetBuildingDef("Headquarters");
def.Build(cell, Orientation.Neutral, null, def.DefaultElements(), 293.15f,
          "DEFAULT_FACADE", playsound: false, GameClock.Instance.GetTime());
// 위치 검증: def.IsValidPlaceLocation(visualizer, cell, orientation, out failReason)
```

**그러나 이것만으로는 안 된다.** 갓 생성된 월드는 시작 구역 말고는 전부 암반이라
`IsValidPlaceLocation` 을 통과하는 빈 공간이 존재하지 않는다.

`TemplateContainer` 는 `cells` 를 포함하고 `TemplateLoader` 의 `PlaceCells` 가 지형 자체를 찍는다.
즉 **템플릿 스탬프는 자기가 들어갈 공간을 스스로 파낸다.** 계획서 G5 의 선택이
"더 안전해서"가 아니라 **작동하는 유일한 방법**이었다.

### 남은 진짜 난제: 위치 선정

바닐라는 월드 그래프의 `WorldGenTags.StartLocation` 태그로 고르는데, 로드된 월드에는 그 그래프가 없다.
직접 판정해야 한다.

- 기존 팟에서 최소 거리
- `GetTemplateBounds(pos, padding)` 만큼의 여유
- 기존 건조물·시작 구역과 비겹침
- 월드 경계 및 우주 구간 회피

### 시작 자원

`TemplateContainer` 에 `pickupables`, `elementalOres`, `buildings` 가 있으므로
시작 자원과 팟이 모두 템플릿에 포함될 가능성이 높다. 실제 YAML 은 아직 확인하지 않았다.
스탬프 후 결과물로 확인하는 편이 빠르다.

---

## 12. Phase 3b 실증 — 플레이어별 시작 구역 (2026-08-01)

빌드 `feature/starting-area-placement@1af57ba`, `podtest` 월드.

```
[StartingArea] PlayerId(76561199073336502) has no printing pod; placing one.
[StartingArea] Stamping 'bases/sandstoneBase' at 90, 193
[StartingArea] Delivered 3 duplicants to PlayerId(76561199073336502)'s new pod.
[StartingArea] Stamp complete at 90, 193
```

소유권 최종 상태:

| 플레이어 | 팟 | 복제체 |
|---|---|---|
| 76561198084204138 (호스트) | 1 | 3 |
| 76561199073336502 (클라이언트) | 1 | 3 |

예외 0건. **기획의 핵심 — 한 소행성, 분리된 시작 위치, 각자의 팟과 복제체 — 이 성립했다.**

### 세 번의 시행착오와 각각의 교훈

**1. 배포하지 않고 테스트를 요청했다.** 코드는 커밋됐지만 게임에 올라간 적이 없었고,
dist 브랜치도 구버전이라 2번째 PC 역시 같은 구버전을 설치했다.
"기능이 안 된다"와 "구버전이 돌고 있다"는 화면상 구분되지 않는다.
→ dist 게시를 `deploy.ps1` 에 넣어 기억해야 하는 단계를 없앴다.

**2. `WorldContainer.worldType` 을 ProcGen 키로 가정했다.** 실제로는 번역 문자열 키였다.
`ProcGen.World` 는 `name`(STRINGS 키)과 `filePath`(실제 키)를 별도로 갖는다.
→ 실패 시 후보 목록을 로그에 남기도록 해서, 같은 정보 부족으로 두 번 추측하지 않게 했다.

**3. 스탬프는 지형을 만들 뿐 시야를 열지 않는다.** 팟은 생성됐고 소유권도 맞았는데 보이지 않았다.
바닐라에서 시작 구역이 보이는 것은 복제체가 거기 서 있어서 `GridVisibility` 가 주변을 밝히기
때문이지, 지형이 생겨서가 아니다. 스탬프한 구역에는 아무도 없다.
→ `GridVisibility.Reveal` + `Grid.Revealed` + `FogOfWarMask.ClearMask` 세 가지를 모두 처리.

### 클라이언트 복제는 하드 싱크 없이 해결했다

클라이언트의 월드는 접속 시 받은 세이브이므로, 이후 호스트가 만든 지형은 그쪽에 존재하지 않았다.
월드를 다시 보내는 대신 **같은 템플릿을 같은 좌표에 찍으라고 알렸다**.

- 템플릿은 양쪽이 이미 게임 파일로 보유
- 건물 NetId 는 좌표에서 파생 → 결과 일치
- 수 MB 대신 수십 바이트

소유권은 이 패킷에 담지 않는다. 호스트가 정하고 `OwnershipSyncPacket` 이 나른다.

### 시작 복제체는 템플릿에 없다

월드의 최초 복제체는 시작 베이스 템플릿이 아니라 게임 시작 로직이 스폰한다.
따라서 스탬프한 구역은 비어서 도착한다.

인쇄와 동일한 경로(`MinionStartingStats.Deliver`)로 팟을 스코프에 넣고 배달하면
소유권 상속과 클라이언트 전파가 **기존 기능만으로** 해결된다. 새로 만든 것이 없다.

---

## 13. 팟별 인쇄 타이머 (G4) + 전멸 복구 — `wt/immigration` 구현 (빌드 통과, 2인 실측 대기)

§2 의 결론("`Immigration` 의 `[Serialize]` 3개를 팟 컴포넌트로 옮긴다")을 구현했다.
아래 출처는 모두 `C:\dev\project\oni-decomp\Assembly-CSharp` 기준이다.

### 13.1 `Immigration` 싱글톤을 읽는 곳 (전수 확인)

| 파일 · 메서드 | 읽는 것 | 어느 팟의 일인가 |
|---|---|---|
| `Immigration.Sim200ms` | `timeBeforeSpawn`, `bImmigrantAvailable` 갱신 | 전 팟 (`IsHalted` 가 "아무 팟이나 가동 중" 판정) |
| `Immigration.EndImmigration` | `spawnIdx++`, 다음 간격으로 리셋 | 호출한 팟 |
| `Telepad.Update` | `ImmigrantsAvailable` → `openPortal`/`closePortal`, 상태 아이템 `NewDuplicantsAvailable`/`Wattson` | `this` 팟 |
| `Telepad.StatesInstance.UpdateMeter` | `GetTimeRemaining()/GetTotalWaitTime()` → 팟 미터 | `master` 팟 |
| `Telepad.RejectAll`, `Telepad.OnAcceptDelivery` | `EndImmigration()` | `this` 팟 |
| `Telepad.GetTimeRemaining` | `Immigration.Instance.GetTimeRemaining()` | `this` 팟 (호출자가 스코프) |
| `TelepadSideScreen.Update` (private) | `ImmigrantsAvailable` → `SetContentState`, `TimeRemainingString` | `targetTelepad` |
| `ImmigrantScreen.OnShow` | `ImmigrantsAvailable` (오디오 스냅샷만) | 열린 화면의 팟 = 내 팟 |
| `ImmigrantScreen.DebugShuffleOptions` | `timeBeforeSpawn = 0` 직접 대입 | 디버그 전용 |
| `HijackedHeadquarters` 138/345/353행 (11월 빌드) (Printerceptor DLC) | `EndImmigration`, `ImmigrantsAvailable` | 팟 지정 없음 |

`ImmigrantsAvailable`(=> 필드)과 `GetTimeRemaining()`(필드 반환)은 IL 20바이트 이하라
Mono 가 인라인할 수 있어 Harmony 대상으로 부적합하다. 그래서 **읽는 쪽(호출자)을 스코프로 감쌌다.**

### 13.2 구조 — 싱글톤을 "지금 다루는 팟의 창"으로

바닐라 코드는 모두 팟을 지정하지 않고 싱글톤에 묻는다. 그 코드를 다시 쓰는 대신:

1. 소유된 팟마다 `PodImmigrationState`(KMonoBehaviour, `[Serialize]` `Initialized` / `TimeBeforeSpawn` /
   `ImmigrantAvailable` / `SpawnIdx` / `HadDuplicants`)를 둔다. `HeadquartersConfig` 와
   `ExobaseHeadquartersConfig` 의 `DoPostConfigureComplete` 포스트픽스로 **프리팹에** 붙인다
   (§9 와 `HeadquartersOwnershipPrefabPatch` 에서 확인한 이유: 런타임에 붙인 컴포넌트에는 저장값이 로드되지 않는다).
2. 특정 팟에 대한 코드는 프리픽스에서 `PodImmigrationService.Enter(pod)` — 팟 값을 싱글톤
   (`timeBeforeSpawn`, `bImmigrantAvailable`, `spawnIdx`; publicizer 로 접근)에 넣고 — 파이널라이저에서
   `Exit()` — 싱글톤 값을 팟에 되쓰고 이전 상태 복원. 중첩 가능(스택).
   포스트픽스는 파이널라이저보다 먼저 돌므로 스코프 안에서 실행된다.
3. 스코프 밖에서는 싱글톤이 **로컬 플레이어 자신의 팟**을 보여준다. 팟을 지정하지 않는 UI·코드는
   "내 팟"을 보게 된다.
4. `Immigration.Sim200ms` 는 분리 모드에서 프리픽스가 대체(return false): 팟마다 자기
   `Operational` 기준으로 독립 진행. 규칙은 `PodImmigrationTimer`(순수 로직, 단위 테스트)가 바닐라를
   그대로 옮긴 것 — `Sim200ms` 의 감소·0 클램프·준비 플래그, `EndImmigration` 의 `spawnIdx++` 와
   마지막 간격 반복, `GetTotalWaitTime` 의 `Math.Min(spawnIdx, len-1)`.

**분리 모드 = 세션 중 + 소유자가 있는 팟이 1개 이상.** 싱글플레이, 소유자 없는 팟(구버전 세이브)은
어떤 패치도 개입하지 않아 바닐라와 동일하다.

초기화: 분리 모드가 처음 켜질 때 호스트 소유 팟 하나가 기존 콜로니 타이머·`spawnIdx` 를 그대로
물려받고(기존 진행 보존), 나머지 팟은 새 콜로니처럼 `spawnInterval[0]` 부터 시작한다.
세션 중 새로 스탬프된 팟도 처음부터 시작한다.

### 13.3 호스트 권위와 동기화

- 준비 완료 판정은 **호스트만** 한다. 클라이언트도 카운트다운은 하지만(미터가 부드럽게 움직이도록)
  `Available` 은 바꾸지 않는다.
- 새 패킷 `PodImmigrationSyncPacket {PodNetId, TimeBeforeSpawn, Available, SpawnIdx}` —
  준비 완료 / 인쇄 종료(`spawnIdx` 변화) / 초기화 시 즉시, 그 외에는 5초 하트비트.
- 세이브에 직렬화되므로 접속·하드 싱크 때 클라이언트는 호스트 값에서 시작한다.
- 업스트림 `PrintingPodSyncer` 의 `[SyncVar] _timeBeforeSpawn`(싱글톤 1개 값을 모든 팟에 복사)은
  분리 모드에서 멈춘다.

### 13.4 인쇄 권한 — 소유자만

| 위치 | 동작 |
|---|---|
| `ImmigrantScreen.InitializeImmigrantScreen` 프리픽스 | 내 팟이 아니면 화면을 열지 않음 (클라이언트 편의) |
| `TelepadSideScreen.Update` 포스트픽스 | 남의 팟이면 `SetContentState(true)` — 버튼 대신 남은 시간 라벨 |
| `PrintingPodSyncer.CmdMakeSelection` / `CmdRejectAll` 프리픽스 (호스트) | `PermissionService.CanPrint(발신자, 팟 NetId)` 실패 시 거부 + `OwnershipLog.Denied("print"/"reject-print")` |
| 같은 두 명령 | 업스트림 `FindTelepad(worldIndex)`(그 월드의 첫 팟) 대신 명령을 받은 팟 `_telepad` 사용 |
| `CmdBroadcastOptions` / `CmdRefreshOptions` / `RpcOptionsReceived` / `RpcOptionsRefreshed` | 분리 모드에서 무시 — "먼저 연 사람의 카드를 모두가 공유"는 팟별 인쇄와 맞지 않는다 |
| `ImmigrantScreenPatch.ClearOptionsLock`, `RpcCloseScreen` 의 화면 닫기 | 스코프의 팟이 내 화면의 팟일 때만 — 상대의 인쇄가 내 카드를 지우거나 내 화면을 닫지 않도록 |

배달 위치와 소유 상속은 기존 경로 그대로다: `Telepad.OnAcceptDelivery` 가 `Grid.PosToCell(this)` 에
배달하고, `DuplicantOwnershipPatch` 의 `PrintingPodContext` 스코프가 팟 소유자를 복제체에 넘긴다.

### 13.5 전멸 복구 (Phase 10 일부)

호스트가 `Sim200ms` 마다 `Components.LiveMinionIdentities` 를 `OwnershipComponent.Owner` 별로 센다.
팟 소유자의 생존 복제체가 0 이면 그 팟을 즉시 준비 완료로 만든다 —
`OwnershipLog.Event("wipe-recovery", 팟 NetId, 소유자, PrintingPod, 월드, "ready")`.

- **무장 조건 `HadDuplicants`**: 소유자가 한 번이라도 생존 복제체를 가졌어야 발동. 시작 복제체가
  아직 배정되기 전인 새 플레이어가 공짜 인쇄를 받지 않게 한다.
- **1회성**: 발동하면 해제되고, 생존 복제체가 다시 생기면 재무장. 0명 상태에서 보급품만 골라
  대기 없이 계속 받는 악용을 막는다. 보급품을 고르거나 거절하면 그 다음은 일반 타이머를 따른다.

### 13.6 발견한 업스트림 결함 — 같은 소행성의 팟 2개가 NetId 충돌

`PrintingPodSyncer.OnSpawn` 이 팟 NetId 를 `("Telepad_" + worldId).GetHashCode()` 로 덮어쓴다(소행성당 1개).
G5 로 두 플레이어의 팟이 한 소행성에 있으면 **두 팟이 같은 NetId** 가 되어 OxySync 명령이 엉뚱한 팟으로
가고 소유권 레지스트리에는 한 팟만 남는다. 항상 다른 건물과 같은 좌표 파생 id
(`NetIdHelper.GetDeterministicBuildingId`)를 쓰도록 바꿨다 — 호스트·클라이언트가 같은 값을 계산한다.
id 가 바뀌면 `OwnershipComponent.RekeyRegistry` 로 레지스트리 항목을 옮긴다.
(처음엔 "세션 중에만" 바꿨으나 통합 검토에서 결함 확인: 호스트는 월드를 띄운 **뒤** 호스팅을 시작하므로
호스트 팟은 옛 id, 세션 중 로드하는 클라이언트는 새 id 가 되어 서로 어긋났다. 세션 여부와 무관하게 고정.
NetId 는 세션 밖에선 쓰이지 않으므로 싱글플레이 동작은 그대로다.)

### 13.7 알려진 한계

- Printerceptor(`HijackedHeadquarters`)와 디버그 도구는 팟을 지정하지 않으므로 **로컬 플레이어(호스트에서는 호스트)의 팟**에 작용한다.
- 세션 중 플레이어가 직접 지은 미니 팟(`ExobaseHeadquarters`)은 `TelepadOwnershipPatch` 가 호스트 소유로 등록한다(기존 동작) → 호스트의 두 번째 팟으로 동작.
- 플레이어가 팟을 2개 이상 가지면 "내 팟" 화면 기준은 첫 번째 팟이다.

---

## 14. Phase 8–10 — 소유권 보존 · 멀티플레이 UI · 오프라인 처리 (wt/ui, 2026-12-12)

> 코드는 빌드로만 확인했다. 게임 안 2인 실증은 아직이다. 아래 디컴파일 근거는 11월 게임 빌드로 다시 뽑은
> `oni-decomp` 기준이다.

### 14.1 Phase 8 점검 결과 — 소유권이 살아남는 경로

| 경로 | 동작 | 판정 |
|---|---|---|
| 세이브 → 로드 | `OwnershipComponent` 의 `[Serialize]` 필드가 세이브에 실리고, `OnSpawn` 이 레지스트리에 `restore` 로 다시 올린다 | 정상 |
| 하드 싱크 (클라이언트가 호스트 세이브 수신) | `SaveHelper` 가 `LoadScreen.DoLoad` 전에 `NetworkIdentityRegistry.Clear()` → 레지스트리 · 대기열 비움 → 새 객체가 `restore` 로 재등록 | 정상. 중복 없음 |
| 세션 종료 | `NetworkIdentityRegistry.Clear()` 가 `OwnershipRegistry.Clear()` 와 `OwnershipSyncPacket.ClearPending()` 을 부른다 | 정상 |
| 객체 파괴 | `OwnershipComponent.OnCleanUp` 이 자기 NetId 의 기록을 지운다 | 정상 (단, 아래 구멍 3) |

메운 구멍:

1. **같은 월드에서 다시 호스팅하면 소유권이 전부 사라졌다.** 세션을 멈추면 `Clear()` 로 레지스트리가 비는데,
   월드는 그대로 떠 있어서 `OnSpawn` 이 다시 돌지 않는다. `GameServer.Start` 는 `RebuildFromScene()` 으로
   NetId 색인만 되살린다. 그 결과 모든 객체가 "소유자 없음 = 누구나 조작 가능"이 됐다.
   → `RebuildFromScene` postfix 에서 장면의 `OwnershipComponent` 를 전부 훑어 레지스트리를 다시 맞춘다
   (`OwnershipReconciler`).
2. **`BuildOrderOwnership.Clear()` 를 부르는 곳이 없었다.** 셀별 "누가 지으라고 했나" 기록이 다음 월드까지 남는다.
   → `NetworkIdentityRegistry.Clear` postfix 에서 호출.
3. **NetId 재지정 시 기록이 고아가 됐다.** 호스트가 세션 중 만든 객체는 클라이언트에서 먼저 임의 NetId 로
   `OnSpawn` 한 뒤 `NetworkIdentity.OverrideNetId(호스트 id)` 로 바뀐다. 옛 id 로 올라간 기록은 영원히 남고,
   호스트 id 로 대기 중인 `OwnershipSyncPacket` 은 `OnSpawn` 이 이미 지나서 영영 수거되지 않는다.
   → `OverrideNetId` prefix/postfix 로 옛 기록을 지우고 새 id 로 `rekey` 등록, 대기열도 그때 수거.
4. 위 1·3 의 안전망으로, 로드/재구성 후 한 번 **재조정**한다. 살아 있는 객체가 없는 기록만 지운다
   (`NetworkIdentityRegistry.Exists` 가 거짓). 컴포넌트 없이 다른 기능이 직접 올린 기록은 건드리지 않는다.

확인용 로그 (로드 직후 세션이 올라오고 3초 뒤, 그리고 재호스팅 시):

```
[Ownership] Summary context=load-host total=6 players=2 components=6 added=0 stale=0 | 7656...01(Alice): PrintingPod=1 Duplicant=2 | 7656...02(Bob): PrintingPod=1 Duplicant=2
```

`context` 는 `load-host` / `load-client`(하드 싱크 포함) / `rebuild`(같은 월드 재호스팅). 정상이라면
호스트와 클라이언트의 플레이어별 숫자가 같고 `added=0 stale=0` 이다. `rebuild` 에서는 `added` 가 전체 수와
같은 것이 정상이다(비워진 것을 다시 채웠으므로).

### 14.2 Phase 9 — UI

**플레이어 이름.** 업스트림의 `Utils.GetPlayerDisplayName(ulong)` 을 쓴다. 순서는
`MultiplayerSession.KnownPlayerNames`(ClientReadyStatusPacket 이 채움) → `ConnectedPlayers[id].PlayerName`
→ `"Player"`. 나간 플레이어는 이 목록에서 빠지므로 `OwnerLabels` 가 한 번 본 이름을 프로세스 수명 동안 기억하고,
한 번도 못 본 소유자는 `Player #1234`(id 끝 네 자리)로 표시한다.

**플레이어 색.** `PlayerColors` — PlayerId 를 splitmix64 로 섞어 색상(hue) 1024칸 중 하나를 고르고 채도 0.65 · 명도 1 로 고정.
동기화도 저장도 필요 없다. Steam id 는 친구끼리 하위 비트만 다르므로 그대로 나누면 비슷한 색이 나온다 — 섞는 이유.

**상세 패널.** `DetailsScreen.UpdateTitle()` (DetailsScreen.cs) 이 이름 아래 부제를 `TabTitle.SetSubText(...)` 로 쓴다
(복제체는 `MinionResume.GetSkillsSubtitle()`, 그 외는 대개 빈 문자열 또는 `InfoDescription.subtitle`).
postfix 에서 `TitleBar.subtextText.text` 앞에 색칠한 `Owner: 이름` 을 붙이고 툴팁을 단다. `Refresh(GameObject)` 가
`UpdateTitle` 을 부르므로 선택할 때마다 갱신된다. 호스트에서는 접속 목록에 없는 소유자에 `(offline)` 을 붙인다
(클라이언트의 접속 목록은 신뢰하지 않음).

**호버 카드.** `SelectToolHoverTextCard.UpdateHoverElements(List<KSelectable>)` 가 객체마다 제목을
`GameUtil.GetUnitFormattedName(go, upperName: true)` 로 만든다(파일 안 유일한 호출). `UpdateHoverElements` 동안만 켜지는
플래그를 두고, 그 사이의 `GetUnitFormattedName(GameObject, bool)` 결과 뒤에 색칠한 `[소유자]` 를 붙인다.

**거부 알림.** 호스트의 `DuplicantControlPermissionPatches.Allow` 가 거부하면 `PermissionService.NotifyRefused` →
(`CommandRefused` 이벤트) → `PermissionRefusedPacket{Command, NetId, OwnerId}` 를 보낸 사람에게만 전송.
클라이언트는 대상 머리 위에 `PopFXManager.SpawnFX(sprite_Negative, ...)` 빨간 팝업 + 채팅 시스템 메시지
(`OxySyncChat.AddSystemMessage`). 같은 대상 · 같은 명령은 2초 안에 한 번만.

**클라이언트 UI 차단 (편의용, 호스트가 여전히 최종 판정).** 클라이언트에서만, 남의 복제체에 대해:

| UI | 패치 지점 (디컴파일) | 동작 |
|---|---|---|
| 이동 명령 | `MoveToLocationTool.Activate(Navigator)` / `Activate(Movable)` | 도구 활성화 자체를 막고 알림 |
| 스킬 | `SkillWidget.OnPointerClick(PointerEventData)` → `skillsScreen.GetMinionIdentity(CurrentlySelectedMinion, ...)` | 클릭 무시, `Negative` 효과음 + 알림 |
| 우선순위 | `JobsTableScreen.ChangePersonalPriority(object,int)` · `ChangeColumnPriority` · `ChangeRowPriority` · `OnResetSettingsClicked` 범위 안의 `ChoreConsumer.SetPersonalPriority` | 남의 복제체 값 변경만 건너뜀, 화면당 알림 1회 |

우선순위는 업스트림 `ChoreConsumerPatch`(SetPersonalPriority postfix)가 클라이언트 값을 먼저 바꾸고 호스트로 보내는 구조라,
막지 않으면 클라이언트 화면만 바뀐 채 호스트와 어긋난다. 원본을 건너뛸 때 `DuplicantPriorityPacket.IsApplying` 을
잠시 켜서 업스트림 postfix 의 전송도 막고, 우선순위 Last 인 postfix 에서 되돌린다.

호스트 UI 는 막지 않는다 — 호스트가 직접 내린 명령은 권한 검사를 받지 않는다는 기존 규칙(§10)과 맞춘 것.

### 14.3 Phase 10 — 오프라인

- 이탈 시 소유권을 옮기거나 지우는 코드는 없다. `OwnershipRegistry.Transfer` · `OwnershipComponent.Revoke` 의
  호출처는 소유권 폴더 밖에 없다.
- 이탈한 플레이어의 복제체는 평소처럼 자율 행동(호흡 · 식사 · 수면 · 일감)한다. 권한 게이트는 직접 명령에만 걸려 있다.
- 남이 명령할 수 없다: `PermissionService.MayAct` 는 기록된 소유자와 비교할 뿐 접속 여부를 보지 않는다.
- 같은 Steam id 로 돌아오면 `PlayerId` 가 같으므로 바로 다시 조작 가능.
- 로그 (`SteamLobby.OnLobbyChatUpdate` · `ExternalTransportServer` 가 쏘는 `MP_HASHES.OnPlayerLeft` / `OnPlayerJoined` 구독):

```
[Ownership] Player left: Bob(7656...02) owns 3 object(s) (PrintingPod=1 Duplicant=2); ownership kept, duplicants continue autonomously, direct control locked to owner
[Ownership] Player joined: Bob(7656...02) owns 3 object(s) (PrintingPod=1 Duplicant=2); owner regains control
```

주의: LAN(LiteNetLib) 경로의 플레이어 id 가 재접속 사이에 유지되는지는 확인하지 않았다. Steam 경로는 Steam id 라 유지된다.

### 14.4 하지 않은 것

- 스케줄 · 식단 · 이름 변경 UI 차단 (호스트 쪽 게이트도 아직 없음).
- 같은 NetId 를 두 살아 있는 객체가 공유할 때(해시 충돌) 한쪽 `OnCleanUp` 이 다른 쪽 기록을 지우는 문제 —
  청사진과 완성 건물은 프리팹 id · 레이어가 달라 NetId 가 다르므로 실사용 경로는 아니라고 판단, 재조정이 다음 로드 때 복구한다.
- 전멸 복구 · 장시간 안정화.

---

## 15. 연구 분리 — 바닐라 연구 구조와 플레이어별 분리 (Phase 7)

디컴파일 기준: 11월 빌드(`C:\dev\project\oni-decomp\Assembly-CSharp`).

### 바닐라 연구는 세이브당 하나다

| 파일 | 확인한 사실 |
|---|---|
| `Research.cs` | 싱글톤 `Research.Instance`. 상태는 `techs`(`List<TechInstance>`), `queuedTech`, `activeResearch` 세 가지. 저장은 `[Serialize] SaveData saveData`(`TechInstance.SaveData[]` + 대상 테크 id) |
| `Research.SetActiveResearch(tech, clearQueue)` | 큐를 비우고 `AddTechToQueue`로 선행 테크를 재귀로 넣은 뒤 티어 순 정렬. 큐의 첫 항목이 진행 중(active), 마지막이 플레이어가 누른 목표(target) |
| `Research.AddResearchPoints(type, pts)` | `activeResearch`가 없으면 **포인트를 버린다**(경고 로그만). 있으면 그 테크의 `progressInventory`에 더하고 `CheckBuyResearch` |
| `Research.CheckBuyResearch` | 비용을 감당하면 비용을 빼고 `TechInstance.Purchased()`, `Game.Trigger(-107300940 ResearchComplete)`, `GetNextTech()` |
| `Research.CancelResearch` | `SetActiveResearch(null)`로 시작하므로 큐에 있는 테크 하나를 취소해도 **큐 전체**가 비워진다. 쌓인 포인트는 남는다 |
| `Research.UseGlobalPointInventory` | 바닐라 어디서도 켜지 않는다. 켜져 있으면 분리하지 않고 바닐라로 둔다 |
| `TechInstance.cs` | `complete` 플래그, `progressInventory`, `UnlockedPOITechIds`. `IsComplete()`가 완료 판정 |
| `Tech.cs` | `Tech.IsComplete()`는 `Research.Instance.Get(this).IsComplete()`. 언락 판정은 결국 전부 이 한 곳을 거친다 |
| `TechItem.cs`, `Database/TechItems.cs` | `TechItems.IsTechItemComplete(id)` → `TechItem.IsComplete()` → 부모 테크 완료 또는 POI 언락(`UnlockedPOITechIds`) |
| `Database/Techs.cs` | 테크 정의(`tier`, `requiredTech`, `costsByResearchTypeID`) |

### 포인트가 들어오는 경로

| 파일 | 경로 |
|---|---|
| `ResearchCenter.cs` | `OnWorkTick` → `ConvertMassToResearchPoints` → `Research.Instance.AddResearchPoints`. `UpdateWorkingState`는 `GetActiveResearch()` 유무로 "연구 대상 없음" 상태와 `ResearchSelectedFlag`를 정하고, `GetPercentComplete`도 같은 전역 연구를 읽는다 |
| `NuclearResearchCenterWorkable.cs` (DLC) | `OnWorkTick`에서 바로 `AddResearchPoints`. 진행 중 테크가 자기 연구 종류를 요구하지 않으면 작업을 멈춘다 |
| `ResearchPointObject.cs` | 스폰 즉시 `Research.Instance.AddResearchPoints(TypeID, 1f)`. 스테이션도 소유자도 없다 |

`AddResearchPoints`에는 "누가"라는 정보가 없다. 그래서 스테이션 작업을 감싸는 프리픽스/파이널라이저가
`ResearchCreditContext`에 스테이션 GameObject를 잠깐 기록하고, `AddResearchPoints` 프리픽스가
그 스테이션의 NetId로 `IOwnershipRegistry.TryGetOwner`를 불러 소유자를 찾는다.

### UI가 읽는 곳

| 파일 | 사실 |
|---|---|
| `PlanScreen.cs` | `GetBuildableState` → `IsDefResearched` → `_researchedDefs` 캐시 → `TechItems.IsTechItemComplete`. 캐시는 바닐라에서 `ResearchComplete` 이벤트 때 비워진다. 연구를 통째로 갈아끼우면 직접 비워야 한다 |
| `ResearchScreen.cs` | `entryMap`(테크→`ResearchEntry`), `currentResearch`, `UpdateProgressBars`. 큐 표시는 `QueueStateChanged` |
| `ResearchEntry.cs` | `OnResearchClicked` → 클라이언트에서는 upstream `ResearchRequestPacket`으로 넘어간다. `OnResearchCanceled`는 바닐라 `CancelResearch`를 바로 부른다(패킷 없음) |
| `SaveGame.cs`, `SaveLoadRoot.cs` | `SaveGame` 오브젝트에 붙은 KMonoBehaviour는 전부 직렬화된다. 그래서 `SaveGame.OnPrefabInit` 포스트픽스로 `PlayerResearchStore`를 붙이면 별도 저장 경로 없이 세이브에 실린다 |

### 결론: 분리 모델

`Research` 싱글톤을 여러 개로 만드는 대신 **"바닐라에는 이 기기를 쓰는 사람의 연구를 싣는다"**로 정했다.
`Tech.IsComplete()`를 부르는 곳이 수십 군데라 그걸 전부 플레이어 인자로 바꾸는 것은 불가능하지만,
각 기기에서 그 기기 주인의 연구가 `Research.Instance`에 있으면 화면·건설 메뉴·툴팁이 바닐라 그대로 맞다.

- **호스트**: `Research.Instance` = 호스트 연구. 다른 사람 연구는 `PlayerResearchBook`에서 같은 규칙
  (`PlayerResearchState`, 위 표의 바닐라 메서드를 하나씩 옮긴 것)으로 굴린다.
- **클라이언트**: `Research.Instance` = 자기 연구. 직접 계산하지 않는다(`AddResearchPoints`,
  `CheckBuyResearch` 차단). 호스트가 보낸 `PlayerResearchStatePacket`을 받아 `techs`/`queuedTech`/
  `activeResearch`에 그대로 써 넣고, 새로 완료된 테크에 대해 `ResearchComplete`를 발생시킨다.
- **저장**: `PlayerResearchStore.VanillaOwner`가 바닐라 칸에 누구 연구가 있는지 기록한다.
  호스트가 아닌 사람이 기록돼 있으면(클라이언트가 저장한 세이브) 호스트가 세션 시작 때 맞바꾼다.
  0이면 싱글 플레이 이력이라 호스트 것으로 간주한다.
- **R2**: 호스트가 `BuildPacket`/`UtilityBuildPacket`을 처리하기 전에 발신자 연구로 검사하고,
  거부한 패킷은 `SendToAllExcluding` 중계에서도 뺀다. 로그: `[Ownership] action=denied command=build ... reason=not-researched`.
- upstream `ResearchPatch`(진행도 전역 동기화), `ResearchCompletePatch`(완료 전역 방송),
  `WorldStateSyncer.SyncResearchProgress`는 분할 세션에서 꺼진다. 연구가 호스트 하나라는 전제의 코드이기 때문이다.

### 분리하지 못한 것

| 항목 | 이유 / 현재 동작 |
|---|---|
| POI 언락(`UnlockedPOITechIds`) | 월드 물건을 주워 생기는 언락이라 월드 공용으로 둔다. 원격 플레이어 R2 검사도 바닐라 POI 목록을 본다 |
| `ResearchPointObject` 등 스테이션 없는 포인트 | 귀속할 소유자가 없어 호스트에게 간다 |
| 원자력 연구소(DLC) 작업 중지 판정 | 포인트는 소유자에게 가지만, `OnWorkTick`의 "진행 중 테크가 이 종류를 요구하는가" 판정은 호스트 연구를 본다 |
| 스테이션 사이드 스크린·설명문 | 각 기기의 바닐라 연구(그 기기 주인)를 보여준다 |
| 다른 사람의 스테이션 (클라이언트 화면) | 클라이언트는 남의 연구를 모르므로 "연구 대상 없음" 상태를 지우고 중립으로 표시한다 |
| 알림 | upstream `NotificationScreenPatch`가 호스트 알림(연구 관련 포함)을 클라이언트에 그대로 전달한다 |
| `ComplexRecipe.requiredTech` | 판정하는 기기의 `Tech.IsComplete()`, 즉 호스트에서는 호스트 연구 기준 |
| 거부된 건설 주문 | 클라이언트에는 자기가 놓은 청사진이 남는다(호스트·타 클라이언트에는 없음) |
| `UseGlobalPointInventory` | 바닐라가 쓰지 않으므로 지원하지 않고 바닐라로 둔다 |
| 세이브를 싱글로 여는 경우 | `VanillaOwner`의 연구가 보인다. 다른 사람이 자기 연구를 보려면 멀티로 접속해야 한다 |

### 실증 시 확인할 로그

```
[Research] action=claim player=<host>
[Research] action=select player=<client> tech=<id> active=<id> queued=<n>
[Research] action=complete player=<client> tech=<id> source=station
[Research] action=apply player=<client> active=<id> target=<id> completed=<n> new=<n> announce=<bool>
[Ownership] action=denied command=build def=<id> actor=<client> reason=not-researched
```

---

## 16. Phase 6 — 건물 소유권 + 일감 격리 훅 (구현, 2인 실증 대기)

브랜치 `wt/chores`. 디컴파일은 11월 빌드(`C:\dev\project\oni-decomp\Assembly-CSharp`) 기준이며,
아래 줄 번호는 모두 그 판에서 확인한 것이다.

### 일감 격리: 전제조건 하나로 충분한 이유

- **모든 chore 는 `StandardChoreBase` 생성자를 지난다** (`StandardChoreBase.cs:203`). 게임도 여기서
  `IsValid`(229행)·`IsPermitted`·`IsPreemptable` 등 표준 전제조건을 붙인다. 14인자 생성자에 postfix 를 걸어
  `ONIT_IsErrandOwner` 를 추가했다 (`ErrandIsolationPatches.AddPreconditionPatch`).
- **chore 선택은 호스트에서만 돈다.** 클라이언트는 복제체의 `ChoreConsumer` 를 끈다
  (`MinionMultiplayerInitializer`). 따라서 판정은 호스트 한 곳에만 있으면 된다.
- `Chore.Precondition` 은 `sortOrder` 순으로 평가된다. `FetchChore.IsFetchTargetAvailable`(`FetchChore.cs:65`,
  등록 366행)이 `context.data` 에 고른 물건을 채우므로, 우리 전제조건은 `sortOrder = 20000` 으로 그 뒤에 둔다.
  `canExecuteOnAnyThread = false` — 컴포넌트를 읽기 때문이다. 모든 chore 에 이미 메인스레드 전용 전제조건이
  있어 추가 패스는 생기지 않는다.
- 청소(sweep)는 별도 chore 가 아니다. `ClearableManager.CollectChores`(`ClearableManager.cs:82`)가 목적지
  `FetchChore` 의 context 를 만들고 `data` 에 표시된 `Pickupable` 을 넣는다. 그래서 운반 판정에서
  "그 물건에 걸린 청소 지시자"를 함께 본다.
- `FetchChore.gameObject` 는 **목적지**(저장고·건설 중 청사진)다. 운반 = 목적지 소유자 규칙이 그대로 성립한다.

판정 = `ErrandRules.MayPerform(복제체 소유자, 예외 여부, 대상 주장, 청소 주장, 출처 주장)`.
주장(claim)이 하나라도 다른 플레이어면 거부, 아무도 주장하지 않으면 개방.

| 주장 | 출처 |
|---|---|
| 대상 | 대상에 기록된 지시자(해당 chore 종류에 한함) → 없으면 대상 건물/저장고 소유자 → 식물이면 `ReceptacleMonitor.GetReceptacle()` 화분 소유자 |
| 청소 | `Clearable.isMarkedForClear` 가 참일 때 그 물건의 Clear 지시자 |
| 출처 | `pickup.storage` 의 소유자 (남의 냉장고에서 꺼내 먹기 방지) |

예외: chore id `Deconstruct`/`Demolish`(`Database/ChoreTypes.cs:439-440`), 무소유 복제체, 복제체 자신이
대상인 경우(욕구·구조). `OwnershipType.Duplicant` 는 주장으로 취급하지 않는다.

### 전제조건만으로는 부족한 곳: 물건 고르기

전제조건은 **이미 고른** 물건을 거절할 뿐이다. 가장 가까운 음식이 남의 냉장고에 있으면 그 복제체는 계속
못 먹는다. 그래서 고르는 단계에서 남의 저장고를 뺀다.

- 식사: `ClosestEdibleSensor`(21·33행) → `FetchManager.FindEdibleFetchTarget(Storage, HashSet<Tag>, Tag[])`
  (`FetchManager.cs:548`) → `IsFetchablePickup_Exclude(..., Tag[], Storage destination)`(511행).
  목적지 `Storage` 가 먹는 복제체 자신이므로 그걸로 소유자를 잡는다.
- 운반: `FetchChore.FindFetchTarget(ChoreConsumerState)`(`FetchChore.cs:214`) → `FetchManager.IsFetchablePickup`(427행).
- `[ThreadStatic]` 스코프로 "지금 고르는 복제체의 소유자"를 들고, 필터 postfix 가 남의 출처를 `false` 로 바꾼다.

### 누가 지시했는가 (지시자 기록)

모든 훅은 툴이 아니라 **표시를 실제로 남기는 게임 메서드**의 postfix 다. 원격 지시(패킷 디스패치 →
`PacketContext` 발신자)와 호스트 자신의 입력이 같은 경로로 들어온다.

| 일감 | 패치 대상 | 비고 |
|---|---|---|
| 건설 | `BuildingDef.Instantiate`(`BuildingDef.cs:580`) | BuildTool·BaseUtilityBuildTool·타일 교체 공통. 유틸리티·브리지(`BuildLocationRule.Conduit/WireBridge/LogicBridge`)는 기록 안 함 |
| 굴착 | `DigTool.PlaceDig`(`DigTool.cs:45`, static) | 반환값이 표시 오브젝트 |
| 걸레질 | `MopTool.OnDragTool` | `Grid.Objects[cell, 8]` 에 `MopPlacer` 를 새로 넣었을 때만(46·53행) |
| 청소 | `Clearable.MarkForClear` / `CancelClearing` | `restoringFromSave` 는 무시 |
| 수확 | `HarvestDesignatable.SetHarvestWhenReady(bool)` | false 면 기록 삭제 |
| 뽑기 | `Uprootable.MarkForUproot` | |
| 포획 | `Capturable.MarkForCapture(bool, PrioritySetting, bool)` | 1인자 오버로드가 여기로 위임 |
| 공격 | `FactionAlignment.SetPlayerTargeted(bool)` | |
| 소독 | `Disinfectable.MarkForDisinfect` | |
| 배관 비우기 | `EmptyConduitWorkable.MarkForEmptying` | chore 타입은 `EmptyStorage`(`EmptyConduitWorkable.cs:141`) |

**호스트 자신의 입력 판별.** 호스트의 클릭에는 `PacketContext` 발신자가 없다. `PlayerController.OnKeyDown`·
`OnKeyUp`·`Update`(드래그 중 매 프레임)와 `KButton.SignalClick`(유저 메뉴 버튼: 수확·소독·비우기·포획)을
prefix/finalizer 로 감싸 `OrderAttribution` 깊이 카운터를 올린다. 이 범위 밖에서 게임이 스스로 남긴 표시
(자동 수확, 로드 복원 등)는 귀속하지 않는다. 즉 무소유 = 개방이다.

### 지시자 저장: 왜 `SaveGame` 에 붙였나

- `SaveLoadRoot.LoadInternal` 은 **인스턴스에 이미 있는 컴포넌트만** 채운다. 없는 선택 컴포넌트는
  `Type.GetType(m_optionalComponentTypeNames[i])`(`SaveLoadRoot.cs:274`)로 찾는데, 모드 어셈블리 타입은
  어셈블리 한정 이름 없이는 해석되지 않을 수 있다. 런타임에 `AddComponent` 한 모드 컴포넌트에 기대면
  로드 후 조용히 사라질 위험이 있다.
- 그래서 일감 지시자는 `SaveGame` 오브젝트에 붙인 `ErrandOrderStore` 하나에 모은다(`SaveGame.OnPrefabInit`
  postfix: 저장된 컴포넌트가 읽히기 전에 이미 존재한다). 키는 `KPrefabID.InstanceID`(세이브/로드 간 안정).
  `[Serialize] List<int>/List<ulong>/List<int>` 병렬 리스트로, `EntombedItemManager` 와 같은 패턴이다.
  `[OnSerializing]` 에서 `KPrefabIDTracker.Get().GetInstance(id) == null` 인 항목을 정리한다.

### 건물 소유권: 완공 시점 잡기

- `Constructable.FinishConstruction`(`Constructable.cs:231`, private)은 완공 건물을 지역 변수로만 들고 있다.
  내부에서 `BuildingDef.Build(cell, orientation, storage, tags, temp, facadeID, playsound, timeBuilt)` 8인자
  오버로드(`BuildingDef.cs:448`)를 부른다(`Constructable.cs:267`). 7인자 오버로드(458행)는 별개 구현이고
  여기서는 쓰이지 않는다.
- 그래서 FinishConstruction prefix 에서 지시자를 `[ThreadStatic]` 로 열고, `Build` 8인자 postfix 가 **한 번만**
  소비한다. 지시자는 청사진의 Build 기록, 없으면 `BuildOrderOwnership`(셀 기준)이다. 셀 계산은
  FinishConstruction 과 같은 `Grid.PosToCell(transform.GetLocalPosition())`.
- 세이브 보존: `BuildingLoader.CreateBuildingComplete`(`BuildingLoader.cs:196`, 인스턴스 메서드) postfix 로
  소유 가능한 **프리팹**에 `OwnershipComponent` 를 미리 붙인다. 로드할 때 채울 컴포넌트가 이미 있는 셈이다.
  소유자가 비어 있으면 아무것도 하지 않는다(싱글플레이 세이브에도 들어가지만 무해).
- 소유 대상 제외: `isUtility`(배관·전선), `IsTilePiece`(타일), 브리지. 공유 네트워크 예외(§2.1).
  저장고 판정은 `StorageLocker`/`Refrigerator`/`RationBox` → `OwnershipType.Storage`, 그 외는 `Building`.

### 클라이언트 동기화: NetworkIdentity 가 없는 건물

업스트림 `BuildingSpawnPatch` 는 일부 건물에만 `NetworkIdentity` 를 붙인다. 소유 건물은 호스트가 완공 시
`RegisterIdentity()` 로 결정적 NetId(`NetIdHelper.GetDeterministicBuildingId` = 셀·프리팹·레이어 해시)를 받는다.
클라이언트에서는 같은 건물에 아직 identity 가 없을 수 있다. `OwnedBuildingIndex` 가 결정적 NetId →
`OwnershipComponent` 를 기억해서, `OwnershipSyncPacket` 이 먼저 오든 건물이 먼저 생기든 두 순서를 다 처리한다.

### 설정 게이트

`DuplicantControlPermissionPatches` 와 같은 모양이다(호스트, 패킷 prefix, `PermissionService.CanConfigureBuilding`).

| command | 대상 |
|---|---|
| `config` | `BuildingConfigPacket.OnDispatched` (사이드 스크린 설정 전부) |
| `assign` / `assign-duplicant` | `AssignmentPacket.OnDispatched` |
| `copy-settings` | `CopySettingsToolPacket.OnDispatched` (대상 건물 기준) |
| `rename` | `UserNameableChangePacket.OnDispatched` |
| `priority` | `Prioritizable.SetMasterPriority`. 발신자 컨텍스트가 있을 때만. 모든 우선순위 경로의 종착점 |
| `cancel-construct` | `BuildingActionPacket` 중 `CancelConstruct` 만. 해체는 개방 |

### 알려진 한계

- 즉시 건설/샌드박스로 생긴 건물은 `FinishConstruction` 을 거치지 않아 무소유.
- `FetchAreaChore` 가 근처 운반을 묶어 가져갈 때 묶인 운반 각각은 다시 판정되지 않는다.
- 침대 등 자동 배정(`Assignable` 자동 배정)은 게이트 밖.
- 드래그 취소 도구(`CancelPacket`)는 통합 후 게이트 추가(`BuildingConfigPermissionPatches.CancelDragGate`):
  칸 안에 다른 플레이어가 지시한 일감 표시가 있으면 호스트가 그 칸 취소 전체를 거부하고 다른 클라이언트로의
  중계도 막는다(`[Ownership] action=denied command=cancel-<종류>`). 보낸 클라이언트 화면에서는 이미 지워진
  상태로 남다가 다음 전체 동기화 때 바로잡힌다(우클릭 취소와 같은 한계).
- 거부된 설정/우선순위는 보낸 클라이언트 화면에서만 바뀐 것처럼 보인다(되돌림 패킷 없음, Phase 9 UI).
