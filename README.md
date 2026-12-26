# EtaRankingCrawler
2027년 1월 1일 업데이트 중지가 예정된 [TWChatOverlay](https://github.com/TWHome-Git/TWChatOverlay)의 에타 정보를 수동/연계 방식으로 업데이트하는 프로그램입니다.

![EtaRankingCrawler](EtaRankingCrawler_Public.png)

## 사용법
1. 다운로드: [Releases 페이지](https://github.com/Bad-Factory/EtaRankingCrawler/releases)에서 최신 버전을 다운로드합니다.
   - 설치 프로그램 사용 시 `TWChatOverlay.exe`가 있는 폴더를 선택하면 내부에 `TWChatOverlay (EtaFix)` 폴더가 생성되고, `TWChatOverlay` 폴더 루트에 `TWChatOverlay (EtaFix).lnk` 바로가기가 만들어집니다.
2. 실행: `TWChatOverlay (EtaFix).exe`를 실행합니다.
   - 실행 위치의 상위 폴더에 `TWChatOverlay.exe`가 감지되면 경로가 자동 설정되고 작업이 자동으로 시작됩니다.
3. **TWChatOverlay 폴더** 입력란에 대상 폴더 경로를 입력하거나 **찾아보기** 버튼으로 선택합니다.
   - 선택한 경로는 `%LocalApplicationData%\EtaRankingCrawler\settings.json`에 자동 저장되며, 다음 실행 시 자동으로 불러옵니다.
4. **작업 실행** 버튼을 눌러 크롤링을 시작합니다.
   - 진행률 바, 현재 상태, 누적 건수, 실시간 로그가 UI에 표시됩니다.
   - 기존 `<TWChatOverlay 폴더>\Cache\remote\EtaRankingService.json`의 `LastUpdate` 기준 1일(`LastUpdate + 1일`)이 지나지 않았으면 크롤링을 자동으로 건너뜁니다.
5. 필요 시 **작업 중지** 버튼을 눌러 수집을 중단합니다.
   - 브라우저 종료와 함께 작업이 중지됩니다.
6. 수집이 완료되거나 갱신 주기 미도달로 건너뛰면 `<TWChatOverlay 폴더>\Cache\remote\EtaRankingService.json`이 최신 상태로 유지된 채 실행 중인 `TWChatOverlay.exe`를 종료 후 재실행하고 크롤러가 자동 종료됩니다.

## 동작방식
1. **경로 감지 및 프로필 초기화**
   - 상위 폴더의 `TWChatOverlay.exe` 존재 여부를 우선 확인하고, 없으면 저장된 `TWChatOverlay` 폴더 경로를 정규화해 `<폴더>\Cache\remote\EtaRankingService.json` 출력 경로를 준비합니다.
   - 브라우저 프로필은 `%LocalApplicationData%\EtaRankingCrawler\pw_profile`에 분리·유지하며, 잔존 락 파일(`SingletonLock`, `SingletonCookie`, `SingletonSocket`)을 정리합니다.
2. **갱신 주기 검사 (`ShouldCrawlAsync`)**
   - 기존 `EtaRankingService.json`의 `LastUpdate`를 파싱해 `LastUpdate.AddDays(1)` 이전이면 크롤링을 취소(건너뜀)하고 오버레이 재실행·종료 흐름으로 넘어갑니다.
3. **브라우저 실행 및 최적화**
   - Microsoft Playwright의 Chromium(`LaunchPersistentContextAsync`, 실패 시 `LaunchAsync` 폴백)으로 대상 랭킹 페이지에 접속합니다.
   - `RouteAsync`로 `image`, `media`, `font` 리소스를 차단하고, `AddInitScriptAsync` 및 `MutationObserver`로 `.rank_top`, `.eta_top3` 요소를 제거해 파싱 속도와 화면 부담을 줄입니다.
4. **대량 수집, 캐릭터 분류 및 `Rank` 재부여**
   - 대상 서버(`하이아칸` `sc=7`, `네냐플` `sc=16`)별로 `cc=99`, `pagesize=255` 페이지를 순회하며 `ExtractPageAsync`로 데이터를 수집하고 `(CharacterCode, UserId)` 기준으로 중복을 제거합니다.
   - 수집된 항목을 `CharacterCode`별로 그룹화·정렬한 뒤 각 캐릭터 그룹 내 등장 순서대로 `Rank`를 `1`부터 순차 재부여합니다.
5. **원자적 JSON 저장 및 오버레이 재실행**
   - 수집된 데이터를 `CollectDate`, `LastUpdate`, `Servers` 구조의 JSON(UTF-8 BOM 없음)으로 직렬화하고, 임시 파일(`.tmp`)에 기록한 뒤 `File.Move(..., overwrite: true)`로 원자적으로 덮어씁니다.
   - 기존 `TWChatOverlay.exe` 프로세스가 실행 중이면 종료(`CloseMainWindow` 시도 후 필요 시 트리 강제 종료)한 뒤 재실행하고 크롤러를 종료합니다.
