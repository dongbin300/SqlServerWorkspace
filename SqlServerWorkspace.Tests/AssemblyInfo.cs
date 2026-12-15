// 앱이 정적 전역 상태(ResourceManager, Cache)와 단일 WPF Application을 쓰므로 테스트를 병렬로 돌리지 않는다.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
