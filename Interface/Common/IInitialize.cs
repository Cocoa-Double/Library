namespace Cocoa.Lib.Common
{
    public interface IInitialize
    {
        public void Initialize(object param);
    }

    /// <summary>
    /// 초기화 인자를 제네릭으로 받는 초기화 계약입니다.
    /// object 를 받는 <see cref="IInitialize"/> 와 달리 값 타입 인자도 박싱하지 않습니다.
    /// Factory.CreateWith 는 인스턴스가 이 인터페이스를 구현하면 이쪽을 부릅니다.
    /// </summary>
    /// <typeparam name="TParam">초기화 인자 타입.</typeparam>
    public interface IInitialize<in TParam>
    {
        public void Initialize(TParam param);
    }
}
