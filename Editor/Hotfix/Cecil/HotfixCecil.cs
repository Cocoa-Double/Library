using Mono.Cecil;

namespace Cocoa.Lib.Editor.Hotfix
{
    //== 주입기·패치 빌더·도구가 함께 쓰는 Mono.Cecil 도우미입니다.
    internal static class HotfixCecil
    {
        //== 필요한 부분만 읽고(Deferred) 파일을 잡아 두지 않는(InMemory) 읽기 설정. 읽은 뒤 같은 파일을 바로 덮어쓸 수 있습니다.
        public static ReaderParameters Deferred(IAssemblyResolver resolver = null)
        {
            return new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true, AssemblyResolver = resolver };
        }

        //== 맨 바깥에 붙은 수식자(modreq·modopt — virtual 메서드의 in 매개변수의 InAttribute 등)를 뗍니다.
        public static TypeReference StripModifiers(TypeReference type)
        {
            TypeReference current = type;
            while (current is IModifierType modifier)
            {
                current = modifier.ElementType;
            }

            return current;
        }

        //== StripModifiers 에 더해 byref 안쪽의 수식자도 뗍니다(in 매개변수 = modreq 가 붙은 T&). 비교용 이름을 맞출 때 씁니다.
        public static TypeReference StripModifiersThroughByRef(TypeReference type)
        {
            TypeReference current = StripModifiers(type);
            if (current is ByReferenceType byReference && byReference.ElementType is IModifierType)
            {
                return new ByReferenceType(StripModifiersThroughByRef(byReference.ElementType));
            }

            return current;
        }

        //== 전체 이름이 fullName 인 특성. 없으면 null.
        public static CustomAttribute FindAttribute(ICustomAttributeProvider provider, string fullName)
        {
            Mono.Collections.Generic.Collection<CustomAttribute> attributes = provider.CustomAttributes;
            for (int i = 0; i < attributes.Count; i++)
            {
                if (attributes[i].AttributeType.FullName == fullName)
                {
                    return attributes[i];
                }
            }

            return null;
        }

        public static bool HasAttribute(ICustomAttributeProvider provider, string fullName)
        {
            return FindAttribute(provider, fullName) != null;
        }
    }
}
